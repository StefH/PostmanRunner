using Microsoft.Extensions.Logging.Abstractions;
using PostmanRunner.Models;
using PostmanRunner.Schema;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PostmanRunner.Tests;

public class PostmanCollectionRunnerTests
{
    [Fact]
    public async Task RunAsync_SampleCollection_For_GoogleFolder_UsesLocalServerAndPassesAssertion()
    {
        // Arrange
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200).WithBody("Local response"));

        var collectionJson = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Stef-Test.postman_collection.json"));
        var environmentJson = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "ENV.postman_environment.json"));

        var collection = Assert.IsType<PostmanCollection>(PostmanCollection.FromJson(collectionJson));
        var environment = Assert.IsType<PostmanEnvironment>(PostmanCollection.EnvironmentFromJson(environmentJson));
        environment.SetVariable("googleBaseUrl", Assert.IsType<string>(server.Url));

        using var httpClientFactory = new TestHttpClientFactory();
        var runner = new PostmanCollectionRunner(httpClientFactory, NullLogger<PostmanCollectionRunner>.Instance);

        // Act
        var result = await runner.RunAsync(collection, environment, "Google", new PostmanRunSettings { DelayBetweenRequests = TimeSpan.Zero });

        // Assert
        Assert.True(result.Success, Assert.Single(result.Requests).Error);
        Assert.Equal(1, result.TotalRequests);
        Assert.Equal(1, result.SuccessfulAssertions);
        Assert.Equal(0, result.FailedAssertions);

        var request = Assert.Single(result.Requests);
        Assert.Equal(200, request.StatusCode);
        Assert.Equal("Local response", request.ResponseBody);
        Assert.StartsWith(server.Url, request.Url);

        var assertion = Assert.Single(request.Assertions);
        Assert.Equal("check http status", assertion.Name);
        Assert.True(assertion.Success, assertion.Error?.Message);
        Assert.Single(server.LogEntries);
    }

    [Fact]
    public async Task RunAsync_WithoutFolderName_RunsEveryTopLevelFolder()
    {
        using var server = CreateServer();
        using var httpClientFactory = new TestHttpClientFactory();
        var runner = new PostmanCollectionRunner(httpClientFactory, NullLogger<PostmanCollectionRunner>.Instance);
        var collection = Assert.IsType<PostmanCollection>(PostmanCollection.FromJson(CreateCollection(Assert.IsType<string>(server.Url))));
        var progress = new RecordingProgress<PostmanRunnerProgress>();

        var result = await runner.RunAsync(
            collection,
            null,
            settings: new PostmanRunSettings { DelayBetweenRequests = TimeSpan.Zero },
            progress: progress);

        Assert.True(result.Success);
        Assert.Equal(2, result.TotalRequests);
        Assert.Equal(new[] { "Folders/First/Call", "Folders/Second/Call" }, result.Requests.Select(x => x.Path));
        Assert.Equal(new[] { 1, 2 }, progress.Updates.Select(x => x.Index));
        Assert.All(progress.Updates, update => Assert.Equal(2, update.MaxRequests));
        Assert.Equal(2, server.LogEntries.Count);
    }

    [Fact]
    public async Task RunAsync_WithFolderName_RunsOnlyMatchingTopLevelFolder()
    {
        using var server = CreateServer();
        using var httpClientFactory = new TestHttpClientFactory();
        var runner = new PostmanCollectionRunner(httpClientFactory, NullLogger<PostmanCollectionRunner>.Instance);
        var collection = Assert.IsType<PostmanCollection>(PostmanCollection.FromJson(CreateCollection(Assert.IsType<string>(server.Url))));

        var result = await runner.RunAsync(collection, null, "Second", new PostmanRunSettings { DelayBetweenRequests = TimeSpan.Zero });

        Assert.True(result.Success);
        var request = Assert.Single(result.Requests);
        Assert.Equal("Folders/Second/Call", request.Path);
        Assert.Single(server.LogEntries);
    }

    [Fact]
    public async Task RunAsync_ReportsPathHttpVerbAndResolvedUrl()
    {
        using var server = CreateServer();
        using var httpClientFactory = new TestHttpClientFactory();
        var runner = new PostmanCollectionRunner(httpClientFactory, NullLogger<PostmanCollectionRunner>.Instance);
        var collection = Assert.IsType<PostmanCollection>(PostmanCollection.FromJson(CreateCollection(Assert.IsType<string>(server.Url))));
        var progress = new RecordingProgress<PostmanRunnerProgress>();

        await runner.RunAsync(
            collection,
            null,
            "Second",
            new PostmanRunSettings { DelayBetweenRequests = TimeSpan.Zero },
            progress,
            cancellationToken: default);

        var update = Assert.Single(progress.Updates);
        Assert.Equal(1, update.Index);
        Assert.Equal(1, update.MaxRequests);
        Assert.Equal("Folders/Second/Call", update.Path);
        Assert.Equal("GET", update.HttpVerb);
        Assert.Equal($"{server.Url}/", update.Url);
    }

    [Fact]
    public async Task RunAsync_WithUnknownFolderName_Throws()
    {
        using var server = CreateServer();
        using var httpClientFactory = new TestHttpClientFactory();
        var runner = new PostmanCollectionRunner(httpClientFactory, NullLogger<PostmanCollectionRunner>.Instance);
        var collection = Assert.IsType<PostmanCollection>(PostmanCollection.FromJson(CreateCollection(Assert.IsType<string>(server.Url))));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => runner.RunAsync(collection, null, "Missing"));

        Assert.Contains("Folder 'Missing' was not found", exception.Message);
        Assert.Empty(server.LogEntries);
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Updates { get; } = [];

        public void Report(T value) => Updates.Add(value);
    }

    private static WireMockServer CreateServer()
    {
        var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200));
        return server;
    }

    private static string CreateCollection(string url) => $$"""
        {
          "info": { "name": "Folders", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
          "item": [
            { "name": "First", "item": [{ "name": "Call", "request": { "method": "GET", "url": { "raw": "{{url}}" } } }] },
            { "name": "Second", "item": [{ "name": "Call", "request": { "method": "GET", "url": { "raw": "{{url}}" } } }] }
          ]
        }
        """;
}