using PostmanRunner.Schema;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PostmanRunner.Tests;

public partial class SandboxTests
{
    [Fact]
    public async Task SendRequest_UsesScopesAtDispatchIncludingMutations()
    {
        // Arrange
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/environment-first").UsingPost())
            .RespondWith(Response.Create().WithStatusCode(200).WithBody("ok"));
        server.Given(Request.Create().WithPath("/environment-second").UsingPost())
            .RespondWith(Response.Create().WithStatusCode(200).WithBody("ok"));
        using var client = new HttpClient();
        using var sandbox = new PostmanSandbox(client, TimeSpan.FromSeconds(15));
        var environment = new PostmanEnvironment();
        environment.SetVariable("googleBaseUrl", server.Url!);
        environment.SetVariable("value", "environment-old");
        var context = new PostmanExecutionContext(environment,
            [new PostmanVariable { Key = "collection", Value = "collection-value" }],
            [new PostmanVariable { Key = "global", Value = "global-value" }]);
        context.IterationData["iteration"] = "iteration-value";

        // Act
        var result = await sandbox.ExecuteScriptAsync("""
            pm.environment.set('value', 'environment-first');
            pm.variables.set('local', 'local-first');
            pm.sendRequest({ url: '{{googleBaseUrl}}/{{value}}', method: 'POST',
                header: [{key: 'X-Values', value: '{{local}}/{{collection}}/{{global}}/{{iteration}}'}],
                body: {mode: 'raw', raw: '{{value}}'} }, (err, res) => {
                    pm.test('first request', () => pm.expect(err).to.equal(null));
                });
            pm.environment.set('value', 'environment-second');
            pm.variables.set('local', 'local-second');
            pm.sendRequest({ url: '{{googleBaseUrl}}/{{value}}', method: 'POST',
                header: [{key: 'X-Values', value: '{{local}}/{{collection}}/{{global}}/{{iteration}}'}],
                body: {mode: 'raw', raw: '{{value}}'} }, (err, res) => {
                    pm.test('second request', () => pm.expect(err).to.equal(null));
                });
            """, context.ToJson());

        // Assert
        Assert.True(result.Success, result.Error);
        Assert.Equal(2, result.Assertions.Count());
        Assert.All(result.Assertions, assertion => Assert.True(assertion.Success, assertion.Error?.Message));
        var events = result.Events.Where(x => x.Name.StartsWith("execution.request.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, events.Length);
        Assert.All(events, entry => Assert.Equal(4, entry.Arguments.Count));
        var requests = server.LogEntries.Select(x => x.RequestMessage!).OrderBy(x => x.Path).ToArray();
        Assert.Equal(2, requests.Length);
        Assert.Equal("/environment-first", requests[0].Path);
        Assert.Equal("POST", requests[0].Method);
        Assert.Equal("local-first/collection-value/global-value/iteration-value", Assert.Single(requests[0].Headers!["X-Values"]));
        Assert.Equal("environment-first", requests[0].Body);
        Assert.Equal("/environment-second", requests[1].Path);
        Assert.Equal("POST", requests[1].Method);
        Assert.Equal("local-second/collection-value/global-value/iteration-value", Assert.Single(requests[1].Headers!["X-Values"]));
        Assert.Equal("environment-second", requests[1].Body);
    }

    [Fact]
    public async Task SendRequest_StringUrlUsesCurrentScopePrecedenceAndCallbackMutations()
    {
        // Arrange
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/local").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200).WithBody("ok"));
        server.Given(Request.Create().WithPath("/iteration").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200).WithBody("ok"));
        using var client = new HttpClient();
        using var sandbox = new PostmanSandbox(client, TimeSpan.FromSeconds(15));
        var environment = new PostmanEnvironment();
        environment.SetVariable("googleBaseUrl", server.Url!);
        environment.SetVariable("value", "environment");
        environment.SetVariable("nested", "{{value}}");
        var context = new PostmanExecutionContext(environment);
        context.IterationData["value"] = "iteration";

        // Act
        var result = await sandbox.ExecuteScriptAsync("""
            pm.variables.set('value', 'local');
            pm.sendRequest('{{googleBaseUrl}}/{{nested}}', (err, res) => {
                pm.test('first', () => pm.expect(err).to.equal(null));
                pm.variables.unset('value');
                pm.sendRequest('{{googleBaseUrl}}/{{nested}}', (err, res) => {
                    pm.test('second', () => pm.expect(err).to.equal(null));
                });
            });
            """, context.ToJson());

        // Assert
        Assert.True(result.Success, result.Error);
        Assert.Equal(2, result.Assertions.Count());
        Assert.All(result.Assertions, assertion => Assert.True(assertion.Success, assertion.Error?.Message));
        var requests = server.LogEntries.Select(x => x.RequestMessage!).ToArray();
        Assert.Equal(["/local", "/iteration"], requests.Select(x => x.Path));
        Assert.All(requests, request => Assert.Equal("GET", request.Method));
    }

    [Fact]
    public async Task SendRequest_UndefinedVariableReportsErrorToCallbackWithoutSending()
    {
        // Arrange
        using var server = WireMockServer.Start();
        using var client = new HttpClient();
        using var sandbox = new PostmanSandbox(client, TimeSpan.FromSeconds(15));

        // Act
        var script = $$$"""
            pm.sendRequest('{{{server.Url}}}/{{missing}}', (err, res) => {
                pm.test('missing variable', () => pm.expect(err.message).to.include("Postman variable 'missing' is not defined."));
            });
            """;
        var result = await sandbox.ExecuteScriptAsync(script);

        // Assert
        Assert.True(result.Success, result.Error);
        var assertion = Assert.Single(result.Assertions);
        Assert.True(assertion.Success, assertion.Error?.Message);
        Assert.Empty(server.LogEntries);
    }
}
