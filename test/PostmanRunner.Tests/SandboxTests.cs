using Jint;
using PostmanRunner.Models;
using PostmanRunner.Schema;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PostmanRunner.Tests;

public partial class SandboxTests
{
    [Fact]
    public void FunctionToString_WithDefaultEngine_ReturnsNativeRepresentation()
    {
        // Arrange
        using var engine = new Engine();

        // Act
        var result = engine.Evaluate("""
            function myUtils() {
                return 42;
            }

            myUtils.toString();
            """);

        // Assert
        Assert.Equal("function myUtils() { [native code] }", result.AsString());
    }

    [Fact]
    public async Task CollectionVariableFunction_CanValidateResponseAndPersistSessionId()
    {
        // Arrange
        using var sandbox = new PostmanSandbox();
        var context = new PostmanExecutionContext();

        // Act
        var preRequestResult = await sandbox.ExecuteScriptAsync("""
            function myUtils() {
                function verifyResponseJsonSchema() {
                    const schema = {
                        type: "object",
                        required: ["sessionId"],
                        properties: {
                            sessionId: { type: "string", minLength: 1 }
                        }
                    };

                    pm.test("Verify response schema", function () {
                        pm.response.to.have.jsonSchema(schema);
                    });
                }

                return { verifyResponseJsonSchema };
            }

            pm.collectionVariables.set('my-utils', myUtils.toString());
            """, context.ToJson(), "prerequest");

        // Assert
        Assert.True(preRequestResult.Success, preRequestResult.Error);

        // Act
        context.ApplyResult(preRequestResult.Result);

        // Assert
        Assert.Contains("function myUtils()", context.GetVariable("my-utils"));

        // Arrange
        context.Response = CreateResponse();

        // Act
        var postResponseResult = await sandbox.ExecuteScriptAsync("""
            const myUtils = eval(`(${pm.collectionVariables.get('my-utils')})()`);

            pm.test("check http status", function () {
                pm.response.to.have.status(200);
            });

            myUtils.verifyResponseJsonSchema();

            const responseData = pm.response.json();
            const sessionId = responseData.sessionId;

            pm.environment.set("my.Vars.SessionId", sessionId);
            """, context.ToJson(), "test");

        // Assert
        Assert.True(postResponseResult.Success, postResponseResult.Error);
        Assert.Collection(postResponseResult.Assertions,
            assertion => AssertSuccessfulAssertion(assertion, "check http status"),
            assertion => AssertSuccessfulAssertion(assertion, "Verify response schema"));

        // Act
        context.ApplyResult(postResponseResult.Result);

        // Assert
        Assert.Equal("test-session-12345", context.GetVariable("my.Vars.SessionId"));
    }

    [Fact]
    public async Task ResponseScript_CanCheckStatusAndPersistEnvironmentVariable()
    {
        // Arrange
        using var sandbox = new PostmanSandbox();
        var context = new PostmanExecutionContext { Response = CreateResponse() };

        // Act
        var execution = await sandbox.ExecuteScriptAsync("""
            pm.test("Check response status", function () {
                pm.response.to.have.status(200);
            });

            const responseData = pm.response.json();

            pm.environment.set("my.Vars.SessionId", responseData.sessionId);

            pm.expect(pm.environment.get("my.Vars.SessionId"))
                .to.equal("test-session-12345");
            """, context.ToJson(), "test");

        // Assert
        Assert.True(execution.Success, execution.Error);
        AssertSuccessfulAssertion(Assert.Single(execution.Assertions), "Check response status");

        // Act
        context.ApplyResult(execution.Result);

        // Assert
        Assert.Equal("test-session-12345", context.GetVariable("my.Vars.SessionId"));
    }

    [Fact]
    public async Task ExecuteScriptAsync_Should_Execute_SendRequest_And_Persist_Environment_Variable()
    {
        // Arrange
        using var server = WireMockServer.Start();

        server.Given(Request.Create()
            .WithPath("/get")
            .UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", "application/json")
                .WithBody("""{"message":"success"}"""));

        using var httpClient = new HttpClient();

        using var sandbox = new PostmanSandbox(httpClient, TimeSpan.FromSeconds(30));

        var javascript = $$"""
            pm.sendRequest({
                url: "{{server.Url}}/get",
                method: "GET"
            }, (err, response) => {
                pm.test("No HTTP error", function () {
                    pm.expect(err).to.equal(null);
                });

                pm.test("Response status is 200", function () {
                    pm.expect(response.code).to.equal(200);
                });

                pm.environment.set("sendRequestCompleted", "true");
            });
            """;

        // Act
        var result = await sandbox.ExecuteScriptAsync(javascript);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Error);
        Assert.True(string.IsNullOrEmpty(result.Error));

        Assert.Equal(2, result.Assertions.Count());

        Assert.All(result.Assertions, assertion =>
        {
            Assert.True(assertion.Success, assertion.Error?.Message);
        });

        Assert.Single(server.FindLogEntries(Request.Create()
            .WithPath("/get")
            .UsingGet()));

        var environmentVariables = result.Result
            .GetProperty("environment")
            .GetProperty("values")
            .EnumerateArray();

        var variable = Assert.Single(environmentVariables, x => x.GetProperty("key").GetString() == "sendRequestCompleted");
        Assert.Equal("true", variable.GetProperty("value").GetString());
    }

    private static void AssertSuccessfulAssertion(PostmanAssertionResult assertion, string name)
    {
        Assert.Equal(name, assertion.Name);
        Assert.True(assertion.Success, assertion.Error?.Message);
        Assert.False(assertion.Skipped);
    }

    private static PostmanResponseClass CreateResponse() => new()
    {
        Code = 200,
        Status = "OK",
        Body = """
            {
                "sessionId": "test-session-12345",
                "myResponse": {
                    "blocks": [],
                    "testStatus": 0
                }
            }
            """,
        ResponseTime = new PostmanResponseTime { Double = 100 }
    };
}
