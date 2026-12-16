using Jint;
using PostmanRunner.Models;
using PostmanRunner.Schema;

namespace PostmanRunner.Tests;

public class SandboxTests
{
    [Fact]
    public void FunctionToString_WithDefaultEngine_ReturnsNativeRepresentation()
    {
        // Arrange
        var engine = new Engine();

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
    public void CollectionVariableFunction_CanValidateResponseAndPersistSessionId()
    {
        // Arrange
        var sandbox = new PostmanSandbox();
        var context = new PostmanExecutionContext();

        // Act
        var preRequestResult = sandbox.ExecuteScript("""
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
        var postResponseResult = sandbox.ExecuteScript("""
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
    public void ResponseScript_CanCheckStatusAndPersistEnvironmentVariable()
    {
        // Arrange
        var sandbox = new PostmanSandbox();
        var context = new PostmanExecutionContext { Response = CreateResponse() };

        // Act
        var execution = sandbox.ExecuteScript("""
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
