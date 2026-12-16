using System.Diagnostics;
using System.Text.Json;
using Jint;
using Jint.Native;
using PostmanRunner.Exceptions;
using PostmanRunner.Models;

namespace PostmanRunner;

public sealed class PostmanSandbox
{
    private static readonly Lazy<string> Bootcode = new(() =>
    {
        using var stream = typeof(PostmanSandbox).Assembly.GetManifestResourceStream("PostmanRunner.Resources.postman-bootcode.js") ?? throw new InvalidOperationException("Embedded bootcode missing.");
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    });

    private readonly Engine _engine;

    private readonly TimeSpan _timeout;

    private readonly Lock _syncRoot = new();

    public PostmanSandbox(TimeSpan? timeout = null)
    {
        _timeout = timeout ?? TimeSpan.FromSeconds(10);

        _engine = new Engine(o =>
        {
            o.TimeoutInterval(_timeout);
            o.RetainFunctionSourceText = true;
        });

        _engine.Execute(HostJavascript, "postman-sandbox-host.js");
        _engine.Execute("(function (bridge) {\n" + Bootcode.Value + "\n}).call(globalThis, sandboxHost.bridge);", "postman-bootcode-wrapped.js");
        _engine.Execute("sandboxHost.receive('initialize', {});");

        WaitForEvent("initialize");

        _engine.Execute("sandboxHost.clearEvents();");
    }

    public JsValue Execute(string javascript)
    {
        lock (_syncRoot)
        {
            return _engine.Evaluate(javascript);
        }
    }

    public PostmanExecutionResult ExecuteScript(string javascript, object? context = null, string listen = "prerequest")
    {
        lock (_syncRoot)
        {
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
            var contextJson = JsonSerializer.Serialize(context ?? new { });

            _engine.Execute("sandboxHost.clearEvents();");

            _engine.Execute($$"""
            sandboxHost.receive(
                "execute",
                "{{executionId}}",
                {{scriptJson}},
                {{contextJson}},
            { allowSkipRequest: false }
            );
            """);

            WaitForEvent(resultEvent);

            var error = GetExecutionError(executionId);

            var resultJson = _engine.Evaluate($"sandboxHost.getResult('{executionId}')").AsString();
            var consoleJson = _engine.Evaluate("sandboxHost.getConsoleEvents()").AsString();
            var eventsJson = _engine.Evaluate("sandboxHost.getEvents()").AsString();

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
    }

    private string GetExecutionError(string executionId)
    {
        return _engine.Evaluate($"sandboxHost.getError('{executionId}')").AsString();
    }

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private void WaitForEvent(string name)
    {
        var watch = Stopwatch.StartNew();
        while (!_engine.Evaluate($"sandboxHost.hasEvent('{name}')").AsBoolean())
        {
            if (watch.Elapsed >= _timeout)
            {
                throw new WaitForEventTimeoutException(
                    $"Waiting for {name}: " + _engine.Evaluate("sandboxHost.getEventNames()").AsString());
            }

            if (!_engine.Evaluate("sandboxHost.pump()").AsBoolean())
            {
                Thread.Sleep(100);
            }
        }
    }

    private const string HostJavascript = """
        const sandboxHost = (() => {
            const handlers = new Map(), events = [], timers = new Map();
            let nextTimer = 0;
            function on(name, fn) { if (!handlers.has(name)) handlers.set(name, []); handlers.get(name).push(fn); return bridge; }
            function off(name, fn) { if (fn === undefined) handlers.delete(name); else { const remaining = (handlers.get(name) || []).filter(f => f !== fn); if (remaining.length) handlers.set(name, remaining); else handlers.delete(name); } return bridge; }
            const bridge = { on, off, removeListener: off,
                once(name, fn) { const wrapper = (...args) => { off(name, wrapper); fn(...args); }; return on(name, wrapper); },
                removeAllListeners(name) { if (name === undefined) handlers.clear(); else handlers.delete(name); return bridge; },
                dispatch(name, ...args) { events.push({name,args}); }
            };
            function schedule(fn, ms, repeat, args) { const id = ++nextTimer, delay = Math.max(0, Number(ms)||0); timers.set(id,{fn,args,repeat,delay,due:Date.now()+delay}); return id; }
            const timeout = (fn,ms,...args)=>schedule(fn,ms,false,args), interval = (fn,ms,...args)=>schedule(fn,ms,true,args), immediate = (fn,...args)=>timeout(fn,0,...args), clear = id=>timers.delete(id);
            Object.assign(globalThis,{bridge,self:globalThis,setTimeout:timeout,clearTimeout:clear,setInterval:interval,clearInterval:clear,setImmediate:immediate,clearImmediate:clear,__uvm_setTimeout:timeout,__uvm_clearTimeout:clear,__uvm_setInterval:interval,__uvm_clearInterval:clear,__uvm_setImmediate:immediate,__uvm_clearImmediate:clear});
            globalThis.console ??= {log(){},warn(){},error(){},info(){},debug(){}};
            function unsupported(api){throw new Error(`${api} is not implemented by the Postman sandbox host.`);}
            globalThis.Blob ??= class Blob {constructor(){unsupported('Blob');}};
            globalThis.File ??= class File extends globalThis.Blob {constructor(){unsupported('File');}};
            globalThis.atob ??= function atob(){unsupported('atob');};
            globalThis.btoa ??= function btoa(){unsupported('btoa');};
            const stringify = JSON.stringify;
            function serialize(value){return stringify(value,(key,item)=>item instanceof Error?{name:item.name,message:item.message,stack:item.stack}:item)??'null';}
            return {bridge,
                receive(name,...args){for(const fn of (handlers.get(name)||[]).slice())fn(...args);},
                pump(){for(const [id,t] of [...timers].sort((a,b)=>a[1].due-b[1].due)){if(t.due>Date.now())continue;timers.delete(id);if(t.repeat){t.due=Date.now()+t.delay;timers.set(id,t);}t.fn(...t.args);return true;}return false;},
                hasEvent:name=>events.some(e=>e.name===name),getEventNames:()=>events.map(e=>e.name).join(', '),clearEvents(){events.length=0;},
                getEvents:()=>serialize(events),getConsoleEvents:()=>serialize(events.filter(e=>e.name==='console'||e.name==='execution.console')),
                getResult:id=>serialize(events.find(e=>e.name===`execution.result.${id}`)?.args[1]??null),
                getError(id){const result=events.find(e=>e.name===`execution.result.${id}`);const failure=events.find(e=>e.name==='error'||e.name==='execution.error'||e.name===`execution.error.${id}`);const error=result?.args[0]||(failure?.name==='error'?failure.args[0]:failure?.args[1]);if(!error)return '';const message=String(error.message||error),stack=error.stack?String(error.stack):'';return stack&&!stack.includes(message)?`${message}\n${stack}`:stack||message;}
            };
        })();
        """;
}