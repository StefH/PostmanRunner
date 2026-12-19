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
    public async Task RunAsync_SampleCollection_For_Google_UsesLocalServerAndPassesAssertion()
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
}
