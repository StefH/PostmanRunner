using System.Net;
using Jint;
using Microsoft.Extensions.Logging.Abstractions;
using PostmanRunner.Models;

namespace PostmanRunner.Tests;

public partial class SandboxTests
{
    private const string SendRequestScript = """
        pm.sendRequest('https://example.test/', (err, response) => {
            pm.test('request completed', () => {
                pm.expect(err).to.equal(null);
                pm.expect(response.code).to.equal(200);
            });
        });
        """;

    [Fact]
    public async Task ExecuteScriptAsync_WaitsAsynchronouslyAndSerializesConcurrentScripts()
    {
        // Arrange
        using var handler = new PendingHandler();
        using var client = new HttpClient(handler);
        using var sandbox = new PostmanSandbox(client, TimeSpan.FromSeconds(15));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // Act
        var first = sandbox.ExecuteScriptAsync(SendRequestScript, cancellationToken: timeout.Token);
        await handler.Started.Task.WaitAsync(timeout.Token);

        // Assert
        Assert.False(first.IsCompleted);

        // Act
        var second = sandbox.ExecuteScriptAsync("pm.test('second', () => pm.expect(1).to.equal(1));", cancellationToken: timeout.Token);

        // Assert
        Assert.False(second.IsCompleted);

        // Arrange
        var executeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Act
        var execute = Task.Run(() =>
        {
            executeStarted.SetResult();
            return sandbox.Execute("1 + 1").AsNumber();
        });
        await executeStarted.Task.WaitAsync(timeout.Token);

        // Assert
        Assert.False(execute.IsCompleted);

        // Act
        handler.Release.TrySetResult();
        var firstResult = await first;
        var secondResult = await second;

        // Assert
        Assert.Equal(2, await execute.WaitAsync(timeout.Token));
        Assert.True(firstResult.Success, firstResult.Error);
        Assert.True(Assert.Single(firstResult.Assertions).Success);
        Assert.True(secondResult.Success, secondResult.Error);
        Assert.Equal("second", Assert.Single(secondResult.Assertions).Name);
    }

    [Fact]
    public async Task ExecuteScriptAsync_CancellationInterruptsHttpAndQueuedExecution()
    {
        // Arrange
        using var handler = new PendingHandler();
        using var client = new HttpClient(handler);
        using var sandbox = new PostmanSandbox(client, TimeSpan.FromSeconds(15));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var activeCancellation = new CancellationTokenSource();
        using var queuedCancellation = new CancellationTokenSource();

        // Act
        var active = sandbox.ExecuteScriptAsync(SendRequestScript, cancellationToken: activeCancellation.Token);
        await handler.Started.Task.WaitAsync(timeout.Token);
        var queued = sandbox.ExecuteScriptAsync("throw new Error('must not run');", cancellationToken: queuedCancellation.Token);
        queuedCancellation.Cancel();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(timeout.Token));

        // Act
        activeCancellation.Cancel();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active.WaitAsync(timeout.Token));
        Assert.True(handler.Cancelled.Task.IsCompletedSuccessfully);

        // Act
        var next = await sandbox.ExecuteScriptAsync("pm.test('next', () => pm.expect(true).to.equal(true));", cancellationToken: timeout.Token);

        // Assert
        Assert.True(next.Success, next.Error);
        Assert.Equal("next", Assert.Single(next.Assertions).Name);
    }

    [Fact]
    public async Task ExecuteScriptAsync_CancellationInterruptsTimerWait()
    {
        // Arrange
        using var sandbox = new PostmanSandbox(timeout: TimeSpan.FromSeconds(15));
        using var cancellation = new CancellationTokenSource();

        // Act
        var execution = sandbox.ExecuteScriptAsync("setTimeout(() => {}, 60000);", cancellationToken: cancellation.Token);

        // Assert
        Assert.False(execution.IsCompleted);

        // Act
        cancellation.Cancel();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task ExecuteScriptAsync_CancelledTimerCannotAffectNextScript()
    {
        // Arrange
        using var sandbox = new PostmanSandbox(timeout: TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource();
        var interrupted = sandbox.ExecuteScriptAsync("setTimeout(() => { throw new Error('stale callback'); }, 300);", cancellationToken: cancellation.Token);

        // Act
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted);
        var next = await sandbox.ExecuteScriptAsync("""
            setTimeout(() => pm.test('next', () => pm.expect(true).to.equal(true)), 600);
            """);

        // Assert
        Assert.True(next.Success, next.Error);
        Assert.True(Assert.Single(next.Assertions).Success);
    }

    [Fact]
    public async Task ExecuteScriptAsync_TimedOutTimerCannotAffectNextScript()
    {
        // Arrange
        using var sandbox = new PostmanSandbox(timeout: TimeSpan.FromSeconds(2));

        // Act
        await Assert.ThrowsAsync<PostmanRunner.Exceptions.WaitForEventTimeoutException>(() => sandbox.ExecuteScriptAsync(
            "setTimeout(() => { throw new Error('stale callback'); }, 3000);"));
        var next = await sandbox.ExecuteScriptAsync("""
            setTimeout(() => pm.test('next', () => pm.expect(true).to.equal(true)), 1300);
            """);

        // Assert
        Assert.True(next.Success, next.Error);
        Assert.True(Assert.Single(next.Assertions).Success);
    }

    [Fact]
    public async Task ExecuteScriptAsync_FailedAbortPreventsReuse()
    {
        // Arrange
        using var sandbox = new PostmanSandbox(timeout: TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource();
        sandbox.Execute("""
            {
                const receive = sandboxHost.receive;
                sandboxHost.receive = function(name, ...args) {
                    if (!name.startsWith('execution.abort.')) {
                        return receive.call(this, name, ...args);
                    }
                };
            }
            """);
        var interrupted = sandbox.ExecuteScriptAsync("setTimeout(() => {}, 60000);", cancellationToken: cancellation.Token);

        // Act
        cancellation.Cancel();
        var interruption = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted);

        // Assert
        var executeError = Assert.Throws<InvalidOperationException>(() => sandbox.Execute("1 + 1"));
        var scriptError = await Assert.ThrowsAsync<InvalidOperationException>(() => sandbox.ExecuteScriptAsync(""));
        Assert.Contains("cannot be reused", executeError.Message);
        Assert.NotNull(executeError.InnerException);
        Assert.Same(executeError.InnerException, interruption.Data["PostmanSandbox.CleanupError"]);
        Assert.Contains("cannot be reused", scriptError.Message);
        Assert.NotNull(scriptError.InnerException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteScriptAsync_DispatchesRequestsWhileHttpIsPending(bool releaseFromTimer)
    {
        // Arrange
        using var handler = new DependentRequestsHandler();
        using var client = new HttpClient(handler);
        using var sandbox = new PostmanSandbox(client, TimeSpan.FromSeconds(4));
        var release = "pm.sendRequest('https://example.test/release', check('release'));";
        var script = $$"""
            function check(name) {
                return (err, response) => pm.test(name, () => {
                    pm.expect(err).to.equal(null);
                    pm.expect(response.text()).to.equal(name);
                });
            }
            pm.sendRequest('https://example.test/wait', check('wait'));
            {{(releaseFromTimer ? $"setTimeout(() => {{ {release} }}, 50);" : release)}}
            """;

        // Act
        var result = await sandbox.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(8));

        // Assert
        Assert.True(result.Success, result.Error);
        Assert.Equal(2, result.Assertions.Length);
        Assert.All(result.Assertions, assertion => Assert.True(assertion.Success, assertion.Error?.Message));
        Assert.Equal(new[] { "release", "wait" }, result.Assertions.Select(assertion => assertion.Name).OrderBy(name => name));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteScriptAsync_InterruptedRequestsCannotAffectNextScript(bool useTimeout)
    {
        // Arrange
        using var handler = new UncooperativeRequestsHandler();
        using var client = new HttpClient(handler);
        using var sandbox = new PostmanSandbox(client, TimeSpan.FromSeconds(2));
        using var cancellation = new CancellationTokenSource();
        var execution = sandbox.ExecuteScriptAsync("""
            pm.sendRequest('https://example.test/one', () => { throw new Error('stale callback'); });
            pm.sendRequest('https://example.test/two', () => { throw new Error('stale callback'); });
            """, cancellationToken: cancellation.Token);
        await handler.BothStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Act
        if (useTimeout)
        {
            await Assert.ThrowsAsync<PostmanRunner.Exceptions.WaitForEventTimeoutException>(() => execution);
        }
        else
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        }

        await handler.BothCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var next = sandbox.ExecuteScriptAsync("""
            setTimeout(() => pm.test('next', () => pm.expect(true).to.equal(true)), 400);
            """);
        handler.Release.TrySetResult();
        await handler.BothFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var result = await next;

        // Assert
        Assert.True(result.Success, result.Error);
        Assert.True(Assert.Single(result.Assertions).Success);
    }

    [Fact]
    public async Task ExecuteScriptAsync_HttpFailureReachesCallback()
    {
        // Arrange
        using var sandbox = new PostmanSandbox();

        // Act
        var result = await sandbox.ExecuteScriptAsync("""
            pm.sendRequest('https://example.test/', (err, response) => {
                pm.test('request failed', () => {
                    pm.expect(err.message).to.include('No HttpClient configured');
                });
            });
            """);

        // Assert
        Assert.True(result.Success, result.Error);
        var assertion = Assert.Single(result.Assertions);
        Assert.True(assertion.Success, assertion.Error?.Message);
    }

    [Fact]
    public async Task RunAsync_CancellationInterruptsPreRequestHttp()
    {
        // Arrange
        using var handler = new PendingHandler();
        var runner = new PostmanCollectionRunner(new HandlerFactory(handler), NullLogger<PostmanCollectionRunner>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource();
        const string collection = """
            {
              "info": { "name": "Cancellation" },
              "item": [{ "name": "API", "item": [{
                "name": "Request",
                "event": [{ "listen": "prerequest", "script": {
                  "type": "text/javascript",
                  "exec": ["pm.sendRequest('https://example.test/', () => {});"]
                }}],
                "request": { "method": "GET", "url": "https://example.test/main" }
              }]}]
            }
            """;

        // Act
        var run = runner.RunJsonAsync(collection, null, "API", new PostmanRunSettings { DelayBetweenRequests = TimeSpan.Zero }, cancellationToken: cancellation.Token);
        await handler.Started.Task.WaitAsync(timeout.Token);
        cancellation.Cancel();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(timeout.Token));
        Assert.True(handler.Cancelled.Task.IsCompletedSuccessfully);
        Assert.Equal(1, handler.RequestCount);
    }

    private sealed class HandlerFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class DependentRequestsHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var name = request.RequestUri!.AbsolutePath.TrimStart('/');
            if (name == "wait")
            {
                await _release.Task.WaitAsync(cancellationToken);
            }
            else if (name == "release")
            {
                _release.TrySetResult();
            }
            else
            {
                throw new InvalidOperationException($"Unexpected request: {name}");
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(name) };
        }
    }

    private sealed class UncooperativeRequestsHandler : HttpMessageHandler
    {
        private int _started;
        private int _cancelled;
        private int _finished;
        public TaskCompletionSource BothStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource BothCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource BothFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() =>
            {
                if (Interlocked.Increment(ref _cancelled) == 2)
                {
                    BothCancelled.TrySetResult();
                }
            });
            if (Interlocked.Increment(ref _started) == 2)
            {
                BothStarted.TrySetResult();
            }

            await Release.Task;
            if (Interlocked.Increment(ref _finished) == 2)
            {
                BothFinished.TrySetResult();
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("late") };
        }
    }

    private sealed class PendingHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            Started.TrySetResult();
            try
            {
                await Release.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Cancelled.TrySetResult();
                throw;
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
        }
    }
}