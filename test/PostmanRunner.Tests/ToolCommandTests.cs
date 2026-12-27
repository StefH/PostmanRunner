using PostmanRunner.Tool;
using Spectre.Console.Cli;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PostmanRunner.Tests;

public class ToolCommandTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("--unknown")]
    [InlineData("--environment")]
    public async Task InvalidArguments_ReturnNonzero(string? option)
    {
        string[] args = option is null ? [] : ["collection.json", "API", option];
        var exitCode = await new CommandApp<RunCommand>().RunAsync(args);

        Assert.NotEqual(0, exitCode);
    }

    [Fact]
    public async Task InvalidLoggingLevel_ReturnsNonzero()
    {
        var collectionPath = Path.Combine(AppContext.BaseDirectory, "Stef-Test.postman_collection.json");
        var exitCode = await new CommandApp<RunCommand>().RunAsync([collectionPath, "Google", "--logging", "Verbose"]);

        Assert.NotEqual(0, exitCode);
    }

    [Fact]
    public async Task NegativeRunSetting_ReturnsNonzero()
    {
        var collectionPath = Path.Combine(AppContext.BaseDirectory, "Stef-Test.postman_collection.json");
        var exitCode = await new CommandApp<RunCommand>().RunAsync([
            collectionPath,
            "Google",
            "--delay-between-requests-ms", "-1"
        ]);

        Assert.NotEqual(0, exitCode);
    }

    [Fact]
    public async Task EmptyEnvironment_ReturnsNonzero()
    {
        var environmentPath = Path.GetTempFileName();
        try
        {
            var collectionPath = Path.Combine(AppContext.BaseDirectory, "Stef-Test.postman_collection.json");
            var exitCode = await new CommandApp<RunCommand>().RunAsync([collectionPath, "Google", "-e", environmentPath]);

            Assert.NotEqual(0, exitCode);
        }
        finally
        {
            File.Delete(environmentPath);
        }
    }

    [Theory]
    [InlineData("Trace")]
    [InlineData("Debug")]
    [InlineData("Information")]
    [InlineData("Warning")]
    [InlineData("Error")]
    [InlineData("Critical")]
    [InlineData("None")]
    public async Task Run_WithoutFolderName_RunsAllTopLevelFoldersWithOptionalLogging(string logLevel)
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200));

        var url = Assert.IsType<string>(server.Url);
        var collectionJson = $$"""
            {
              "info": { "name": "Folders", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
              "item": [
                { "name": "First", "item": [{ "name": "Call", "request": { "method": "GET", "url": { "raw": "{{url}}" } } }] },
                { "name": "Second", "item": [{ "name": "Call", "request": { "method": "GET", "url": { "raw": "{{url}}" } } }] }
              ]
            }
            """;
        var directory = Path.Combine(Path.GetTempPath(), $"postmanrunner-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var collectionPath = Path.Combine(directory, "collection.json");
            await File.WriteAllTextAsync(collectionPath, collectionJson);

            var exitCode = await new CommandApp<RunCommand>().RunAsync([
                collectionPath,
                "--delay-between-requests-ms", "0",
                "--wait-for-event-timeout-ms", "10000",
                "--logging", logLevel
            ]);

            Assert.Equal(0, exitCode);
            Assert.Equal(2, server.LogEntries.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, 200, 0)]
    [InlineData(true, 200, 0)]
    [InlineData(true, 500, 1)]
    public async Task Run_UsesCollectionAndOptionalEnvironment_AndReportsFailure(bool useEnvironment, int statusCode, int expectedExitCode)
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(statusCode));

        var directory = Path.Combine(Path.GetTempPath(), $"postmanrunner-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var collectionJson = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Stef-Test.postman_collection.json"));
            if (!useEnvironment)
            {
                collectionJson = collectionJson.Replace("{{googleBaseUrl}}", server.Url);
            }

            var collectionPath = Path.Combine(directory, "collection.json");
            await File.WriteAllTextAsync(collectionPath, collectionJson);
            var args = new List<string> { collectionPath, "Google" };
            if (useEnvironment)
            {
                var environmentJson = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "ENV.postman_environment.json"));
                var environmentPath = Path.Combine(directory, "environment.json");
                await File.WriteAllTextAsync(environmentPath, environmentJson.Replace("https://www.google.com", server.Url));
                args.AddRange([statusCode == 200 ? "-e" : "--environment", environmentPath]);
            }

            var exitCode = await new CommandApp<RunCommand>().RunAsync(args);

            Assert.Equal(expectedExitCode, exitCode);
            Assert.Single(server.LogEntries);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
