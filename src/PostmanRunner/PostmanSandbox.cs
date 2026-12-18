using System.Diagnostics;
using System.Text.Json;
using Jint;
using Jint.Constraints;
using Jint.Native;
using PostmanRunner.Exceptions;
using PostmanRunner.Models;
using PostmanRunner.Schema;

namespace PostmanRunner;

public sealed class PostmanSandbox : IDisposable
{
    private static readonly Lazy<string> Bootcode = new(() =>
    {
        using var stream = typeof(PostmanSandbox).Assembly.GetManifestResourceStream("PostmanRunner.Resources.postman-bootcode.js")!;
        using var reader = new StreamReader(stream);
        var bootcode = reader.ReadToEnd();

        const string requestDispatch = "t.dispatch(A,o.cursor,e,a,n)";
        const string scopedDispatch = "t.dispatch(A,o.cursor,e,a,n,{_variables:I._variables,environment:I.environment,collectionVariables:I.collectionVariables,globals:I.globals,data:I.data})";
        var index = bootcode.IndexOf(requestDispatch, StringComparison.Ordinal);
        if (index < 0 || bootcode.IndexOf(requestDispatch, index + requestDispatch.Length, StringComparison.Ordinal) >= 0)
        {
            throw new InvalidOperationException("The Postman sandbox request bridge is incompatible with the embedded bootcode.");
        }

        bootcode = bootcode[..index] + scopedDispatch + bootcode[(index + requestDispatch.Length)..];

        // Upstream's silent abort skips listener disposal and the completion event.
        const string abortDispatch = "t.on(P,function(){U.terminate(null,!0)})";
        const string abortWithCleanup = "t.on(P,function(){U.terminate(null)})";
        index = bootcode.IndexOf(abortDispatch, StringComparison.Ordinal);
        if (index < 0 || bootcode.IndexOf(abortDispatch, index + abortDispatch.Length, StringComparison.Ordinal) >= 0)
        {
            throw new InvalidOperationException("The Postman sandbox abort bridge is incompatible with the embedded bootcode.");
        }

        return bootcode[..index] + abortWithCleanup + bootcode[(index + abortDispatch.Length)..];
    });

    private readonly Engine _engine;

    private readonly HttpClient? _httpClient;

    private readonly TimeSpan _timeout;

    private readonly OperationDeadlineConstraint _executionDeadline = new();

    private readonly SemaphoreSlim _syncRoot = new(1, 1);

    private readonly object _lifetimeLock = new();

    private bool _disposed;

    private bool _disposeCompleted;

    private int _operations;

    private Exception? _executionCleanupError;

    public PostmanSandbox(HttpClient? httpClient = null, TimeSpan? timeout = null)
    {
        _httpClient = httpClient;
        _timeout = timeout ?? TimeSpan.FromSeconds(10);

        _engine = new Engine(o =>
        {
            o.Constraint(_executionDeadline);
            o.RetainFunctionSourceText = true;
        });

        try
        {
            _engine.Execute(HostJavascript, "postman-sandbox-host.js");

            _engine.Execute(
                "(function (bridge) {\n" + Bootcode.Value + "\n}).call(globalThis, sandboxHost.bridge);",
                "postman-bootcode-wrapped.js");

            _engine.Execute("sandboxHost.receive('initialize', {});");

            WaitForInitialization();

            _engine.Execute("sandboxHost.clearEvents();");
        }
        catch
        {
            try
            {
                _engine.Dispose();
            }
            finally
            {
                _syncRoot.Dispose();
            }

            throw;
        }
    }

    public JsValue Execute(string javascript)
    {
        BeginOperation();

        try
        {
            _syncRoot.Wait();

            try
            {
                ThrowIfDisposed();
                ThrowIfExecutionCleanupFailed();
                return EvaluateWithTimeout(javascript);
            }
            finally
            {
                _syncRoot.Release();
            }
        }
        finally
        {
            EndOperation();
        }
    }

    public async Task<PostmanExecutionResult> ExecuteScriptAsync(
        string javascript,
        object? context = null,
        string listen = "prerequest",
        CancellationToken cancellationToken = default)
    {
        BeginOperation();

        var acquired = false;

        try
        {
            await _syncRoot.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;

            ThrowIfDisposed();
            ThrowIfExecutionCleanupFailed();
            cancellationToken.ThrowIfCancellationRequested();

            var executionId = Guid.NewGuid().ToString("N");
            var resultEvent = $"execution.result.{executionId}";

            var script = new
            {
                listen,
                script = new
                {
                    type = "text/javascript",
                    exec = javascript.Replace("\r\n", "\n").Split('\n')
                }
            };

            var scriptJson = JsonSerializer.Serialize(script);
            var contextJson = JsonSerializer.Serialize(context ?? new { }, PostmanConverter.Settings);

            ExecuteWithTimeout("sandboxHost.clearEvents();");

            try
            {
                ExecuteWithTimeout($$"""
                    sandboxHost.receive(
                        "execute",
                        "{{executionId}}",
                        {{scriptJson}},
                        {{contextJson}},
                        { allowSkipRequest: false }
                    );
                    """);

                await WaitForEventAsync(resultEvent, executionId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception executionError)
            {
                try
                {
                    AbortExecution(executionId, resultEvent);
                }
                catch (Exception cleanupError)
                {
                    _executionCleanupError = cleanupError;
                    executionError.Data["PostmanSandbox.CleanupError"] = cleanupError;
                }

                throw;
            }

            var error = GetExecutionError(executionId);

            var resultJson = EvaluateWithTimeout($"sandboxHost.getResult('{executionId}')").AsString();
            var consoleJson = EvaluateWithTimeout("sandboxHost.getConsoleEvents()").AsString();
            var eventsJson = EvaluateWithTimeout("sandboxHost.getEvents()").AsString();

            return new PostmanExecutionResult
            {
                ExecutionId = executionId,
                Success = string.IsNullOrEmpty(error),
                Error = error,
                Result = ParseJson(resultJson),
                ConsoleEvents = JsonSerializer.Deserialize<PostmanSandboxEvent[]>(consoleJson) ?? [],
                Events = JsonSerializer.Deserialize<PostmanSandboxEvent[]>(eventsJson) ?? []
            };
        }
        finally
        {
            if (acquired)
            {
                _syncRoot.Release();
            }

            EndOperation();
        }
    }

    public void Dispose()
    {
        lock (_lifetimeLock)
        {
            if (_disposed)
            {
                while (!_disposeCompleted)
                {
                    Monitor.Wait(_lifetimeLock);
                }

                return;
            }

            _disposed = true;

            while (_operations != 0)
            {
                Monitor.Wait(_lifetimeLock);
            }

            try
            {
                _engine.Dispose();
            }
            finally
            {
                try
                {
                    _syncRoot.Dispose();
                }
                finally
                {
                    _disposeCompleted = true;
                    Monitor.PulseAll(_lifetimeLock);
                }
            }
        }
    }

    private void BeginOperation()
    {
        lock (_lifetimeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _operations++;
        }
    }

    private void EndOperation()
    {
        lock (_lifetimeLock)
        {
            _operations--;

            if (_operations == 0)
            {
                Monitor.PulseAll(_lifetimeLock);
            }
        }
    }

    private void ThrowIfDisposed()
    {
        lock (_lifetimeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
    }

    private void AbortExecution(string executionId, string resultEvent)
    {
        if (!EvaluateWithTimeout($"sandboxHost.hasEvent('{resultEvent}')").AsBoolean())
        {
            ExecuteWithTimeout("sandboxHost.clearTimers();");
            ExecuteWithTimeout($"sandboxHost.receive('execution.abort.{executionId}');");
        }

        var watch = Stopwatch.StartNew();
        while (!EvaluateWithTimeout($"sandboxHost.hasEvent('{resultEvent}')").AsBoolean())
        {
            if (watch.Elapsed >= _timeout || !EvaluateWithTimeout("sandboxHost.pump()").AsBoolean())
            {
                throw new InvalidOperationException("Unable to abort the interrupted Postman script.");
            }
        }
    }

    private void ThrowIfExecutionCleanupFailed()
    {
        if (_executionCleanupError is not null)
        {
            throw new InvalidOperationException("The Postman sandbox cannot be reused because cleanup of an interrupted script failed.", _executionCleanupError);
        }
    }

    private string GetExecutionError(string executionId)
    {
        return EvaluateWithTimeout($"sandboxHost.getError('{executionId}')").AsString();
    }

    private JsValue EvaluateWithTimeout(string javascript)
    {
        return RunWithTimeout(() => _engine.Evaluate(javascript));
    }

    private void ExecuteWithTimeout(string javascript)
    {
        RunWithTimeout(() =>
        {
            _engine.Execute(javascript);
            return true;
        });
    }

    private T RunWithTimeout<T>(Func<T> operation)
    {
        _executionDeadline.Begin(_timeout);

        try
        {
            return operation();
        }
        finally
        {
            _executionDeadline.End();
        }
    }

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);

        return document.RootElement.Clone();
    }

    private void WaitForInitialization()
    {
        var watch = Stopwatch.StartNew();

        while (!_engine.Evaluate("sandboxHost.hasEvent('initialize')").AsBoolean())
        {
            if (watch.Elapsed >= _timeout)
            {
                throw new WaitForEventTimeoutException(
                    "Waiting for initialize: " +
                    _engine.Evaluate("sandboxHost.getEventNames()").AsString());
            }

            if (!_engine.Evaluate("sandboxHost.pump()").AsBoolean())
            {
                Thread.Sleep(100);
            }
        }
    }

    private async Task WaitForEventAsync(string name, string executionId, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pendingRequests = new List<Task<SandboxHttpResult>>();

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (EvaluateWithTimeout($"sandboxHost.hasEvent('{name}')").AsBoolean())
                {
                    return;
                }

                if (watch.Elapsed >= _timeout)
                {
                    throw new WaitForEventTimeoutException(
                        $"Waiting for {name}: " +
                        EvaluateWithTimeout("sandboxHost.getEventNames()").AsString());
                }

                var madeProgress = false;
                var json = EvaluateWithTimeout($"sandboxHost.getPendingRequest('{executionId}')").AsString();
                if (json != "null")
                {
                    pendingRequests.Add(SendSandboxRequestAsync(json, requestCancellation.Token));
                    madeProgress = true;
                }

                var completed = pendingRequests.FindIndex(task => task.IsCompleted);
                if (completed >= 0)
                {
                    var task = pendingRequests[completed];
                    pendingRequests.RemoveAt(completed);
                    var response = await task.ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    ExecuteWithTimeout($$"""
                        sandboxHost.receive(
                            "execution.response.{{executionId}}",
                            {{response.RequestId}},
                            {{response.ErrorJson}} === null ? null : new Error({{response.ErrorJson}}),
                            {{response.ResponseJson}}
                        );
                        """);
                    madeProgress = true;
                }

                if (EvaluateWithTimeout("sandboxHost.pump()").AsBoolean())
                {
                    madeProgress = true;
                }

                if (!madeProgress)
                {
                    var delay = Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
                    await Task.WhenAny(pendingRequests.Cast<Task>().Append(delay)).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            requestCancellation.Cancel();
            foreach (var task in pendingRequests)
            {
                _ = task.ContinueWith(completed => _ = completed.Exception,
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    private async Task<SandboxHttpResult> SendSandboxRequestAsync(string json, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(json);
        var arguments = document.RootElement;
        if (arguments.GetArrayLength() != 5)
        {
            throw new InvalidOperationException("Unexpected sandbox HTTP request arguments.");
        }

        var requestId = arguments[2].GetRawText();
        var requestJson = arguments[3].GetRawText();
        var scopes = arguments[4];

        string responseJson = "null";
        string errorJson = "null";

        try
        {
            if (_httpClient is null)
            {
                throw new InvalidOperationException("No HttpClient configured for the Postman sandbox.");
            }

            var request = JsonSerializer.Deserialize<PostmanRequestClass>(
                requestJson, PostmanConverter.Settings)
                ?? throw new InvalidOperationException("Invalid sandbox HTTP request.");

            var context = new PostmanExecutionContext { Request = request };
            context.ApplyResult(scopes);
            if (scopes.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                context.IterationData = data.Deserialize<Dictionary<string, object?>>(PostmanConverter.Settings)
                    ?? throw new InvalidOperationException("Unable to deserialize sandbox iteration data.");
            }

            using var httpRequest = context.CreateHttpRequest();
            var stopwatch = Stopwatch.StartNew();

            using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cancellationTokenSource.CancelAfter(_timeout);

            using var response = await _httpClient
                .SendAsync(httpRequest, cancellationTokenSource.Token)
                .ConfigureAwait(false);

            var responseBody = await response.Content
                .ReadAsStringAsync(cancellationTokenSource.Token)
                .ConfigureAwait(false);

            var postmanResponse = PostmanResponseBuilder.CreatePostmanResponse(
                response, responseBody, stopwatch.ElapsedMilliseconds);

            responseJson = JsonSerializer.Serialize(postmanResponse, PostmanConverter.Settings);
        }
        catch (Exception ex)
        {
            errorJson = JsonSerializer.Serialize(ex.Message);
        }

        return new SandboxHttpResult(requestId, responseJson, errorJson);
    }

    private sealed record SandboxHttpResult(string RequestId, string ResponseJson, string ErrorJson);

    private const string HostJavascript = """
        const sandboxHost = (() => {
            const handlers = new Map();
            const events = [];
            const timers = new Map();
            const processedRequests = new Set();

            let nextTimer = 0;

            function on(name, fn) {
                if (!handlers.has(name)) {
                    handlers.set(name, []);
                }

                handlers.get(name).push(fn);

                return bridge;
            }

            function off(name, fn) {
                if (fn === undefined) {
                    handlers.delete(name);
                }
                else {
                    const remaining = (handlers.get(name) || []).filter(f => f !== fn);

                    if (remaining.length) {
                        handlers.set(name, remaining);
                    }
                    else {
                        handlers.delete(name);
                    }
                }

                return bridge;
            }

            const bridge = {
                on,
                off,
                removeListener: off,

                once(name, fn) {
                    const wrapper = (...args) => {
                        off(name, wrapper);
                        fn(...args);
                    };

                    return on(name, wrapper);
                },

                removeAllListeners(name) {
                    if (name === undefined) {
                        handlers.clear();
                    }
                    else {
                        handlers.delete(name);
                    }

                    return bridge;
                },

                dispatch(name, ...args) {
                    if (name.startsWith('execution.request.')) {
                        const scopes = serialize(args.pop());
                        args = JSON.parse(serialize(args));
                        events.push({ name, args, scopes });
                    }
                    else {
                        events.push({ name, args });
                    }
                }
            };

            function schedule(fn, ms, repeat, args) {
                const id = ++nextTimer;
                const delay = Math.max(0, Number(ms) || 0);

                timers.set(id, {
                    fn,
                    args,
                    repeat,
                    delay,
                    due: Date.now() + delay
                });

                return id;
            }

            const timeout = (fn, ms, ...args) => schedule(fn, ms, false, args);
            const interval = (fn, ms, ...args) => schedule(fn, ms, true, args);
            const immediate = (fn, ...args) => timeout(fn, 0, ...args);
            const clear = id => timers.delete(id);

            Object.assign(globalThis, {
                bridge,
                self: globalThis,
                setTimeout: timeout,
                clearTimeout: clear,
                setInterval: interval,
                clearInterval: clear,
                setImmediate: immediate,
                clearImmediate: clear,
                __uvm_setTimeout: timeout,
                __uvm_clearTimeout: clear,
                __uvm_setInterval: interval,
                __uvm_clearInterval: clear,
                __uvm_setImmediate: immediate,
                __uvm_clearImmediate: clear
            });

            globalThis.console ??= {
                log() {},
                warn() {},
                error() {},
                info() {},
                debug() {}
            };

            function unsupported(api) {
                throw new Error(`${api} is not implemented by the Postman sandbox host.`);
            }

            globalThis.Blob ??= class Blob {
                constructor() {
                    unsupported('Blob');
                }
            };

            globalThis.File ??= class File extends globalThis.Blob {
                constructor() {
                    unsupported('File');
                }
            };

            globalThis.atob ??= function atob() {
                unsupported('atob');
            };

            globalThis.btoa ??= function btoa() {
                unsupported('btoa');
            };

            const stringify = JSON.stringify;

            function serialize(value) {
                return stringify(value, (key, item) =>
                    item instanceof Error
                        ? {
                            name: item.name,
                            message: item.message,
                            stack: item.stack
                        }
                        : item
                ) ?? 'null';
            }

            return {
                bridge,

                receive(name, ...args) {
                    for (const fn of (handlers.get(name) || []).slice()) {
                        fn(...args);
                    }
                },

                pump() {
                    for (const [id, t] of [...timers].sort((a, b) => a[1].due - b[1].due)) {
                        if (t.due > Date.now()) {
                            continue;
                        }

                        timers.delete(id);

                        if (t.repeat) {
                            t.due = Date.now() + t.delay;
                            timers.set(id, t);
                        }

                        t.fn(...t.args);

                        return true;
                    }

                    return false;
                },

                clearTimers() {
                    timers.clear();
                },

                hasEvent(name) {
                    return events.some(e => e.name === name);
                },

                getEventNames() {
                    return events.map(e => e.name).join(', ');
                },

                clearEvents() {
                    events.length = 0;
                    processedRequests.clear();
                },

                getPendingRequest(id) {
                    const event = events.find(e =>
                        e.name === `execution.request.${id}` &&
                        !processedRequests.has(e));

                    if (!event) {
                        return 'null';
                    }

                    processedRequests.add(event);

                    return serialize([...event.args, JSON.parse(event.scopes)]);
                },

                getEvents() {
                    return serialize(events.map(({ name, args }) => ({ name, args })));
                },

                getConsoleEvents() {
                    return serialize(events.filter(e =>
                        e.name === 'console' ||
                        e.name === 'execution.console'));
                },

                getResult(id) {
                    return serialize(
                        events.find(e =>
                            e.name === `execution.result.${id}`)?.args[1] ?? null);
                },

                getError(id) {
                    const result = events.find(e =>
                        e.name === `execution.result.${id}`);

                    const failure = events.find(e =>
                        e.name === 'error' ||
                        e.name === 'execution.error' ||
                        e.name === `execution.error.${id}`);

                    const error = result?.args[0] ||
                        (failure?.name === 'error'
                            ? failure.args[0]
                            : failure?.args[1]);

                    if (!error) {
                        return '';
                    }

                    const message = String(error.message || error);
                    const stack = error.stack ? String(error.stack) : '';

                    return stack && !stack.includes(message)
                        ? `${message}\n${stack}`
                        : stack || message;
                }
            };
        })();
        """;
}