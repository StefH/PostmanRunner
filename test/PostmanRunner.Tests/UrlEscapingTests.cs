using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PostmanRunner.Models;
using PostmanRunner.Schema;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PostmanRunner.Tests;

public class UrlEscapingTests
{
    [Theory]
    [InlineData("q", "A&B", "?q=A%26B")]
    [InlineData("a&b=c", "x=y&z", "?a%26b%3Dc=x%3Dy%26z")]
    [InlineData("a%20b", "a%20b%26c%3Dd", "?a%20b=a%20b%26c%3Dd")]
    [InlineData("q", "%2F%ff%25", "?q=%2F%ff%25")]
    [InlineData("q", "%GG% %A", "?q=%25GG%25%20%25A")]
    [InlineData("q", "café 😃", "?q=caf%C3%A9%20%F0%9F%98%83")]
    [InlineData("q", "before%20{{value}}/after", "?q=before%20A%26B%20%2520%2Fafter")]
    [InlineData("{{key}}", "{{nested}}", "?k%26%3D%20%252F=preA%26B%20%2520post")]
    [InlineData("q", "{{empty}}", "?q=")]
    public async Task RunAsync_StructuredQuery_EncodesComponentsAndPreservesEscapes(string key, string value, string expectedQuery)
    {
        // Arrange
        using var server = CreateServer();
        using var httpClientFactory = new TestHttpClientFactory();
        var runner = new PostmanCollectionRunner(httpClientFactory, NullLogger<PostmanCollectionRunner>.Instance);
        var environment = CreateEnvironment();
        var collection = CreateCollection(server.Url!, [new PostmanQueryParam { Key = key, Value = value }]);

        // Act
        var result = await runner.RunAsync(collection, environment, "API", new PostmanRunSettings { DelayBetweenRequests = TimeSpan.Zero });

        // Assert
        var request = Assert.Single(result.Requests);
        Assert.True(result.Success, request.Error);
        Assert.Equal(200, request.StatusCode);
        var received = Assert.Single(server.LogEntries).RequestMessage;
        Assert.NotNull(received);
        Assert.Equal(expectedQuery, received.RawQuery);
    }

    [Fact]
    public async Task RunAsync_StructuredQuery_PreservesOrderDuplicatesAndKeyOnlyParameters()
    {
        // Arrange
        using var server = CreateServer();
        using var httpClientFactory = new TestHttpClientFactory();
        var runner = new PostmanCollectionRunner(httpClientFactory, NullLogger<PostmanCollectionRunner>.Instance);
        var collection = CreateCollection(server.Url!,
        [
            new PostmanQueryParam { Key = "flag name", Value = null },
            new PostmanQueryParam { Key = "empty", Value = "" },
            new PostmanQueryParam { Key = "skip", Value = "no", Disabled = true },
            new PostmanQueryParam { Key = "q", Value = "one&two" },
            new PostmanQueryParam { Key = "q", Value = "three" }
        ]);

        // Act
        var result = await runner.RunAsync(collection, null, "API", new PostmanRunSettings { DelayBetweenRequests = TimeSpan.Zero });

        // Assert
        var request = Assert.Single(result.Requests);
        Assert.True(result.Success, request.Error);
        var received = Assert.Single(server.LogEntries).RequestMessage;
        Assert.NotNull(received);
        Assert.Equal("?flag%20name&empty=&q=one%26two&q=three", received.RawQuery);
    }

    [Fact]
    public async Task RunAsync_StructuredQuery_ServerReceivesDecodedValuesWithoutExtraParameters()
    {
        // Arrange
        using var server = CreateServer();
        using var httpClientFactory = new TestHttpClientFactory();
        var runner = new PostmanCollectionRunner(httpClientFactory, NullLogger<PostmanCollectionRunner>.Instance);
        var collection = CreateCollection(server.Url!,
        [
            new PostmanQueryParam { Key = "search%20key", Value = "a%20b&{{value}}" }
        ]);

        // Act
        var result = await runner.RunAsync(collection, CreateEnvironment(), "API", new PostmanRunSettings { DelayBetweenRequests = TimeSpan.Zero });

        // Assert
        var request = Assert.Single(result.Requests);
        Assert.True(result.Success, request.Error);
        var received = Assert.Single(server.LogEntries).RequestMessage;
        Assert.NotNull(received);
        Assert.NotNull(received.Query);
        var parameter = Assert.Single(received.Query);
        Assert.Equal("search key", Uri.UnescapeDataString(parameter.Key));
        Assert.Equal("a b&A&B %20", Assert.Single(parameter.Value));
    }

    [Fact]
    public async Task RunAsync_QueryWithUndefinedVariable_FailsWithoutSendingRequest()
    {
        // Arrange
        using var server = CreateServer();
        using var httpClientFactory = new TestHttpClientFactory();
        var runner = new PostmanCollectionRunner(httpClientFactory, NullLogger<PostmanCollectionRunner>.Instance);
        var collection = CreateCollection(server.Url!, [new PostmanQueryParam { Key = "q", Value = "{{missing}}" }]);

        // Act
        var result = await runner.RunAsync(collection, null, "API", new PostmanRunSettings { DelayBetweenRequests = TimeSpan.Zero });

        // Assert
        Assert.False(result.Success);
        Assert.Contains("Postman variable 'missing' is not defined.", Assert.Single(result.Requests).Error);
        Assert.Empty(server.LogEntries);
    }

    private static WireMockServer CreateServer()
    {
        var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/query").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200));
        return server;
    }

    private static PostmanEnvironment CreateEnvironment()
    {
        var environment = new PostmanEnvironment();
        environment.SetVariable("value", "A&B %20");
        environment.SetVariable("key", "k&= %2F");
        environment.SetVariable("nested", "pre{{value}}post");
        environment.SetVariable("empty", "");
        return environment;
    }

    private static PostmanCollection CreateCollection(string serverUrl, PostmanQueryParam[] query)
    {
        var address = new Uri(serverUrl);
        var queryJson = JsonSerializer.Serialize(query);
        var collectionJson = $$"""
            {
              "info": { "name": "URL escaping" },
              "item": [{
                "name": "API",
                "item": [{
                  "name": "Request",
                  "request": {
                    "method": "GET",
                    "url": {
                      "protocol": "http",
                      "host": "{{address.Host}}",
                      "port": "{{address.Port}}",
                      "path": "query",
                      "query": {{queryJson}}
                    }
                  }
                }]
              }]
            }
            """;
        return PostmanCollection.FromJson(collectionJson)
            ?? throw new InvalidOperationException("Invalid test collection.");
    }
}
