using Jint;
using PostmanRunner.Schema;

namespace PostmanRunner.ConsoleApp;

internal static class SandboxTests
{
    internal static void Test()
    {
        if (true)
        {
            var engine = new Engine();

            var result = engine.Evaluate("""
                function myUtils() {
                    return 42;
                }

                myUtils.toString();
                """);

            Console.WriteLine(result.AsString());
        }

        if (true)
        {
            var sandbox = new PostmanSandbox();
            var context = new PostmanExecutionContext();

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
                """, 
                context.ToJson(), 
                "prerequest");

            Console.WriteLine($"Pre-request success: {preRequestResult.Success}");
            Console.WriteLine($"Pre-request error: {preRequestResult.Error}");

            context.ApplyResult(preRequestResult.Result);

            Console.WriteLine("=== STORED FUNCTION ===");
            Console.WriteLine(context.GetVariable("my-utils"));

            context.Response = new PostmanResponseClass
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

            var postResponseResult = sandbox.ExecuteScript("""
                const myUtils = eval(`(${pm.collectionVariables.get('my-utils')})()`);

                pm.test("check http status", function () {
                    pm.response.to.have.status(200);
                });

                myUtils.verifyResponseJsonSchema();

                const responseData = pm.response.json();
                const sessionId = responseData.sessionId;

                pm.environment.set("my.Vars.SessionId", sessionId);
                """, 
                context.ToJson(), 
                "test");

            Console.WriteLine($"Post-response success: {postResponseResult.Success}");
            Console.WriteLine($"Post-response error: {postResponseResult.Error}");

            context.ApplyResult(postResponseResult.Result);

            foreach (var assertion in postResponseResult.Assertions)
            {
                Console.WriteLine($"{(assertion.Success ? "PASS" : "FAIL")}: {assertion.Name}");

                if (assertion.Error is not null)
                {
                    Console.WriteLine(assertion.Error.Message);
                }
            }

            Console.WriteLine($"Session ID: {context.GetVariable("my.Vars.SessionId")}");
        }

        if (true)
        {
            var sandbox = new PostmanSandbox();

            var context = new PostmanExecutionContext
            {
                Response = new PostmanResponseClass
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
                }
            };

            var execution = sandbox.ExecuteScript("""
                pm.test("Check response status", function () {
                    pm.response.to.have.status(200);
                });

                const responseData = pm.response.json();

                pm.environment.set("my.Vars.SessionId", responseData.sessionId);

                pm.expect(pm.environment.get("my.Vars.SessionId"))
                    .to.equal("test-session-12345");
                """, 
                context.ToJson(), 
                "test");

            Console.WriteLine($"Execution success: {execution.Success}");
            Console.WriteLine($"Execution error: {execution.Error}");

            context.ApplyResult(execution.Result);

            var sessionId = context.GetVariable("my.Vars.SessionId");

            Console.WriteLine($"Session ID: {sessionId}");

            if (sessionId != "test-session-12345")
            {
                throw new InvalidOperationException("Session ID was not persisted.");
            }
        }
    }
}