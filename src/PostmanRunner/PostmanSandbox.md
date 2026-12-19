# PostmanSandbox

## Overview

`PostmanSandbox` allows the `PostmanRunner` .NET 10 library to execute existing Postman JavaScript scripts without installing Postman, Newman or Node.js on the target machine.

The implementation uses [Jint](https://github.com/sebastienros/jint) as its managed JavaScript interpreter and the original [Postman Sandbox](https://github.com/postmanlabs/postman-sandbox) browser bootcode to provide the `pm` API. Rather than implementing Postman assertions and variable APIs in C#, the library reuses Postman's own JavaScript implementation.

Node.js and npm are required only when generating the bootcode.

## Generating the Postman bootcode

### 1. Clone

```powershell
git clone https://github.com/postmanlabs/postman-sandbox.git
Set-Location .\postman-sandbox
```

### 2. Install dependencies and generate the bootcode

```powershell
npm ci
npm run cache
```

This generates the following two files:

```
.cache\
    bootcode.js
    bootcode.browser.js
```

The browser version is used because Jint does not provide a Node.js runtime. The generated browser cache exports a loader function rather than the raw JavaScript payload.

### 3. Extract the browser bootcode

```powershell
node -e "const load = require('./.cache/bootcode.browser.js'); load((err, code) => { if (err) throw err; if (typeof code !== 'string' || !code.trim()) throw new Error('Invalid bootcode'); require('node:fs').writeFileSync('postman-bootcode.js', code, 'utf8'); console.log('Wrote postman-bootcode.js (' + Buffer.byteLength(code, 'utf8') + ' bytes)'); });"
```

The resulting `postman-bootcode.js` contains the JavaScript payload used by Jint.

### 4. Validate and record the build

```powershell
node --check .\postman-bootcode.js
git rev-parse HEAD
node --version
npm --version
node -p "require('./package.json').version"
Get-FileHash .\postman-bootcode.js -Algorithm SHA256
```

Record the working commit and versions so the bundle can be reproduced. For subsequent builds, check out that commit before running `npm ci`. The bootcode and bridge protocol are internal implementation details that may change between upstream versions.

## Embedding the bootcode

Copy `postman-bootcode.js` into `PostmanRunner/Resources/` and configure the project file:

```xml
<ItemGroup>
    <EmbeddedResource Include="Resources/postman-bootcode.js"
                      LogicalName="PostmanRunner.Resources.postman-bootcode.js" />
</ItemGroup>
```

The resource is compiled into the library assembly. Load it once using a static `Lazy<string>`:

```csharp
private static readonly Lazy<string> _bootcode = new(LoadBootcode);

private static string LoadBootcode()
{
    const string resourceName = "PostmanRunner.Resources.postman-bootcode.js";

    using var stream = typeof(PostmanSandbox).Assembly.GetManifestResourceStream(resourceName)
        ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' not found.");

    using var reader = new StreamReader(stream);
    return reader.ReadToEnd();
}
```

No separate JavaScript file or Node.js installation is required at runtime. Preserve the applicable upstream and bundled dependency license notices when distributing the resource.

## Initializing Jint

Use a Jint version that exposes `RetainFunctionSourceText` and enable it when constructing the engine:

```csharp
_engine = new Engine(options =>
{
    options.TimeoutInterval(_timeout);
    options.RetainFunctionSourceText = true;
});
```

`RetainFunctionSourceText` is essential for existing collections that store JavaScript utility functions in collection variables:

```javascript
pm.collectionVariables.set("utils", chatbotUtils.toString());
```

A subsequent script can reconstruct that function:

```javascript
const utils = eval(`(${pm.collectionVariables.get("utils")})()`);
```

Without source retention, Jint may return `function chatbotUtils() { [native code] }`. Evaluating that string fails with `Unexpected identifier 'code'`, preventing subsequent statements, including environment variable updates, from executing. Enabling this option resolved that failure in the OCC Chatbot collection scenario.

## How the sandbox host works

The browser bootcode normally runs inside a worker. Jint is a JavaScript interpreter, not a browser or Node.js host, so `PostmanSandbox` supplies a small JavaScript adapter named `sandboxHost`.

The adapter implements:

- A bridge with `on`, `once`, `off`, `removeListener`, `removeAllListeners` and `dispatch`.
- An inbound event dispatcher (`receive`) and an outbound event queue.
- Timer functions and a pump that processes due callbacks on the owning Jint engine.
- Compatibility globals required by the bootcode, including `self`, `console`, `File`, `Blob`, `atob` and `btoa`. The current placeholder implementations for the last four APIs throw if called; they are not full browser implementations.

The bridge must be available before executing the bootcode. Pass the same bridge explicitly into the wrapper to preserve its binding during startup:

```csharp
_engine.Execute(HostJavascript, "postman-sandbox-host.js");
_engine.Execute(
    "(function (bridge) {\n" + bootcode + "\n}).call(globalThis, sandboxHost.bridge);",
    "postman-bootcode-wrapped.js");

_engine.Execute("sandboxHost.receive('initialize', {});");
WaitForInitialization();
```

At this point the upstream sandbox is initialized. The `pm` object is created for each Postman script execution, rather than being a permanent global available to arbitrary `Evaluate` calls.

## Executing a script

`ExecuteScriptAsync(string javascript, object? context = null, string listen = "prerequest", CancellationToken cancellationToken = default)` performs the following operations:

1. Generates a unique execution ID.
2. Creates a Postman event definition containing the script lines and the execution phase (`prerequest` or `test`).
3. Serializes the execution context using `System.Text.Json`.
4. Clears previous outbound events and dispatches an `execute` event to the sandbox.
5. Waits for `execution.result.{executionId}`, pumping timers as necessary and enforcing a timeout.
6. Reads the returned execution state, script errors, console events and assertions.
7. Returns a `PostmanExecutionResult` to the caller.

The C# host serializes access to an individual engine while allowing multiple `pm.sendRequest()` HTTP calls to run concurrently. It continues pumping timers and dispatching new requests during HTTP I/O, and delivers HTTP completions to the engine under the same execution gate. Each request resolves variables against a snapshot of the active local, iteration, environment, collection and global scopes taken at the time of the call, including earlier script mutations. Timer waits and HTTP I/O are asynchronous, and the cancellation token cancels gate waits, timer waits and in-flight HTTP calls; synchronous JavaScript engine calls during runtime remain subject to Jint's timeout, while sandbox initialization is not. Construction and `Execute()` remain synchronous. Separate collection runs create separate sandbox instances to isolate JavaScript and variable state.

When an execution ends or is interrupted, the host cancels any outstanding HTTP operations and ignores their late completions. On interruption it clears pending timers, aborts the script and waits for listener cleanup before allowing another operation. If cleanup cannot be confirmed, the original error is propagated with the cleanup exception in `Exception.Data["PostmanSandbox.CleanupError"]`, and the sandbox rejects subsequent executions; dispose it and create a new instance.

The embedded, pinned bootcode's request dispatch is adapted at load time to include those scope snapshots. Its abort handler is also adapted to run the upstream completion and listener cleanup. If the generated bootcode changes, verify and update both adaptations before replacing the resource; sandbox initialization fails explicitly when either expected bridge is absent or ambiguous.

Dispose the sandbox when finished to release its Jint engine and synchronization resources. `Dispose()` blocks until active execution finishes and rejects queued or new operations; do not call it from an in-flight operation or its HTTP callback. The injected `HttpClient` remains owned by the caller and is not disposed by the sandbox.

## Execution context and collection runner

`PostmanCollectionRunner` uses the strongly typed schema models under `Schema/`, including `PostmanCollection`, `PostmanEnvironment`, `PostmanItems`, `PostmanRequestClass` and `PostmanResponseClass`. It uses `PostmanConverter.Settings` when serializing schema types with custom union and enum converters.

`PostmanExecutionContext` maintains the request, response and variable scopes. The sandbox receives environment variables, collection variables, globals, local variables (`_variables`), iteration data (`data`), the request and, during post-response execution, the HTTP response.

`PostmanExecutionContext.CreateHttpRequest()` builds an `HttpRequestMessage` from the current request and variable scopes. The caller owns and must dispose the returned message.

For each request in the selected folder or all top-level folders, the runner:

1. Executes collection, folder and request pre-request scripts in that order.
2. Applies the modified request and variable snapshots returned by the sandbox.
3. Resolves remaining request variables and sends the HTTP request using `IHttpClientFactory`.
4. Supplies the HTTP response to the execution context.
5. Executes collection, folder and request post-response scripts in that order.
6. Applies updated variables and collects assertion results.
7. Waits for the configured `PostmanRunSettings.DelayBetweenRequests` (200 ms by default, in the current runner also after the final request).

The sandbox itself does not send the main HTTP request. The C# collection runner owns HTTP execution, logging, cancellation during script waits and HTTP calls/delays, and request sequencing.

### Variable persistence

The verified sandbox execution result returns complete variable snapshots under `environment.values`, `collectionVariables.values`, `globals.values` and `_variables.values`. `PostmanExecutionContext.ApplyResult()` uses these snapshots to update its strongly typed runtime variable lists.

Use `PostmanExecutionContext.ResolveVariables(input)` to expand `{{variable}}` references using the context's variable scopes, including nested references and supported dynamic variables. Undefined or cyclic references and expansions exceeding the maximum depth throw `InvalidOperationException`.

For example, a post-response script can save a session ID for subsequent requests:

```javascript
const responseData = pm.response.json();
pm.environment.set("sessionId", responseData.sessionId);
```

### Assertions and errors

The sandbox emits both `execution.assertion` and `execution.assertion.{executionId}` for each assertion. The runner only consumes the execution-specific events and groups by assertion index to avoid duplicates.

`PostmanExecutionResult.Success` indicates whether the script completed without a script-level error. A failed assertion inside `pm.test()` is captured separately and can leave script execution successful. `PostmanScriptResult.Success` also evaluates the assertion results.

## Example usage

```csharp
using var sandbox = new PostmanSandbox();

var result = await sandbox.ExecuteScriptAsync("""
    pm.test("Check arithmetic", () => {
        pm.expect(1 + 1).to.equal(2);
    });
    pm.environment.set("savedId", "42");
    """);

foreach (var assertion in result.Assertions)
{
    Console.WriteLine($"{(assertion.Success ? "PASS" : "FAIL")}: {assertion.Name}");
}
```

For stateful collection execution, apply the returned execution result to `PostmanExecutionContext` before running the next script.

## Compatibility and limitations

The current implementation has verified support for ordinary JavaScript, `pm.expect()`, `pm.test()`, request header modifications, environment and collection variable mutations, response JSON parsing and function source retention. Other capabilities should be verified against the pinned bootcode with integration tests.

The current host does not implement collection flow control, full cookie management, file uploads, or external package resolution. The collection runner does not implement authentication inheritance or all Postman authorization helpers and URL encoding rules. The presence of an API in the upstream bundle does not guarantee that its required host services are available.

Only execute trusted collections. Keep CLR access disabled, do not log raw execution contexts or unrestricted script console output, and restrict destinations as appropriate. The Jint timeout and the replacement worker bridge are not an operating-system security isolation boundary. Environment snapshots and assertion details may contain credentials or other sensitive data.

## References

- [Postman Sandbox source](https://github.com/postmanlabs/postman-sandbox)
- [Postman Sandbox API reference](https://learning.postman.com/docs/tests-and-scripts/write-scripts/postman-sandbox-reference/overview/)
- [Jint source and documentation](https://github.com/sebastienros/jint)
- [PostmanCollectionReader](https://github.com/HamedFathi/PostmanCollectionReader)
