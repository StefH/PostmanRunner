using System.Text.Json;
using PostmanRunner.Models;
using PostmanRunner.Schema;

namespace PostmanRunner.Tests;

public partial class PostmanExecutionContextTests
{
    [Fact]
    public async Task CreateHttpRequest_UsesCurrentRequestAndVariableValues()
    {
        // Arrange
        var request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            {
              "method": "POST",
              "url": "https://example.com/{{path}}",
              "header": [{ "key": "X-Value", "value": "{{value}}" }],
              "body": { "mode": "raw", "raw": "body {{value}}" }
            }
            """, PostmanConverter.Settings)!;
        var context = new PostmanExecutionContext { Request = request };
        context.Variables.Add(new PostmanVariable { Key = "path", Value = "first" });
        context.Variables.Add(new PostmanVariable { Key = "value", Value = "original" });

        // Act & Assert
        using var first = context.CreateHttpRequest();
        Assert.Equal(HttpMethod.Post, first.Method);
        Assert.Equal("https://example.com/first", first.RequestUri!.AbsoluteUri);
        Assert.Equal("original", Assert.Single(first.Headers.GetValues("X-Value")));
        Assert.Equal("body original", await first.Content!.ReadAsStringAsync());

        context.Variables.Last().Value = "updated";
        context.Request.Method = "PUT";
        using var second = context.CreateHttpRequest();
        Assert.Equal(HttpMethod.Put, second.Method);
        Assert.Equal("updated", Assert.Single(second.Headers.GetValues("X-Value")));
        Assert.Equal("body updated", await second.Content!.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateHttpRequest_AccumulatesRepeatedContentHeaders(bool hasBody)
    {
        // Arrange
        var body = hasBody ? ", \"body\": { \"mode\": \"raw\", \"raw\": \"text\" }" : "";
        var requestJson = $$$"""
            {
              "method": "POST",
              "url": "https://example.com/",
              "header": [
                { "key": "Content-Language", "value": "ignored", "disabled": true },
                { "key": "Content-Language", "value": "en" },
                { "key": "{{headerName}}", "value": "fr" },
                { "key": "X-Example", "value": "first" },
                { "key": "X-Example", "value": "second" }
              ]{{{body}}}
            }
            """;
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(requestJson, PostmanConverter.Settings)!
        };
        context.Variables.Add(new PostmanVariable { Key = "headerName", Value = "content-language" });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal(["en", "fr"], request.Content!.Headers.GetValues("Content-Language"));
        Assert.Equal(["first", "second"], request.Headers.GetValues("X-Example"));
    }

    [Fact]
    public void CreateHttpRequest_ExplicitContentTypeReplacesGeneratedValue()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
                {
                  "method": "POST", "url": "https://example.com/",
                  "header": [{ "key": "Content-Type", "value": "application/custom" }],
                  "body": { "mode": "raw", "raw": "text" }
                }
                """, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("application/custom", Assert.Single(request.Content!.Headers.GetValues("Content-Type")));
    }

    [Fact]
    public void CreateHttpRequest_MultipartContentTypePreservesGeneratedBoundary()
    {
        // Arrange
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
                {
                  "method": "POST", "url": "https://example.com/",
                  "header": [{ "key": "Content-Type", "value": "multipart/form-data" }],
                  "body": { "mode": "formdata", "formdata": [{ "key": "field", "value": "value" }] }
                }
                """, PostmanConverter.Settings)!
        };

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        var contentType = request.Content!.Headers.ContentType!;
        Assert.Equal("multipart/form-data", contentType.MediaType);
        Assert.False(string.IsNullOrEmpty(Assert.Single(contentType.Parameters, x => x.Name == "boundary").Value));
    }

    [Theory]
    [InlineData("{\"mode\":\"urlencoded\",\"urlencoded\":[{\"key\":\"field\",\"value\":\"{{value}}\"}]}", "field=resolved")]
    [InlineData("{\"mode\":\"formdata\",\"formdata\":[{\"key\":\"field\",\"value\":\"{{value}}\"}]}", "resolved")]
    [InlineData("{\"mode\":\"graphql\",\"graphql\":{\"query\":\"query {{value}}\"}}", "query resolved")]
    public async Task CreateHttpRequest_ResolvesVariablesInBodyModes(string body, string expectedContent)
    {
        // Arrange
        var requestJson = $$"""{ "method": "POST", "url": "https://example.com", "body": {{body}} }""";
        var context = new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(requestJson, PostmanConverter.Settings)!
        };
        context.Variables.Add(new PostmanVariable { Key = "value", Value = "resolved" });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Contains(expectedContent, await request.Content!.ReadAsStringAsync());
    }

    [Fact]
    public void CreateHttpRequest_RejectsMissingUrlAndUndefinedVariables()
    {
        // Arrange
        var context = new PostmanExecutionContext();

        // Act & Assert
        var missingUrl = Assert.Throws<InvalidOperationException>(context.CreateHttpRequest);
        Assert.Equal("The Postman request does not contain a URL.", missingUrl.Message);

        // Arrange
        context.Request = JsonSerializer.Deserialize<PostmanRequestClass>("""
            { "url": "https://example.com/{{missing}}" }
            """, PostmanConverter.Settings)!;

        // Act & Assert
        var missingVariable = Assert.Throws<InvalidOperationException>(context.CreateHttpRequest);
        Assert.Equal("Postman variable 'missing' is not defined.", missingVariable.Message);
    }

    [Fact]
    public void ResolveVariables_UsesScopePrecedenceAndExpandsNestedAndRepeatedReferences()
    {
        // Arrange
        var environment = new PostmanEnvironment();
        environment.SetVariable("name", "environment");
        environment.SetVariable("nested", "hello {{name}}");
        var context = new PostmanExecutionContext(environment,
            [new PostmanVariable { Key = "name", Value = "collection" }],
            [new PostmanVariable { Key = "name", Value = "global" }]);
        context.IterationData["name"] = "iteration";
        context.Variables.Add(new PostmanVariable { Key = "name", Value = "local" });

        // Act & Assert
        Assert.Equal("hello local / local", context.ResolveVariables("{{nested}} / {{name}}"));

        // Arrange
        context.Variables.Clear();

        // Act & Assert
        Assert.Equal("hello iteration", context.ResolveVariables("{{nested}}"));
    }

    [Fact]
    public void ResolveVariables_ThrowsForUndefinedAndCyclicVariables()
    {
        // Arrange
        var context = new PostmanExecutionContext();
        context.Variables.Add(new PostmanVariable { Key = "a", Value = "{{b}}" });
        context.Variables.Add(new PostmanVariable { Key = "b", Value = "{{a}}" });

        // Act & Assert
        var missing = Assert.Throws<InvalidOperationException>(() => context.ResolveVariables("{{missing}}"));
        Assert.Equal("Postman variable 'missing' is not defined.", missing.Message);
        var cycle = Assert.Throws<InvalidOperationException>(() => context.ResolveVariables("{{a}}"));
        Assert.Equal("Cyclic Postman variable reference 'a'.", cycle.Message);
        Assert.Equal("unchanged", context.ResolveVariables("unchanged"));
    }

    [Fact]
    public void ResolveVariables_EnforcesMaximumExpansionDepth()
    {
        // Arrange
        var context = new PostmanExecutionContext();
        for (var i = 0; i < PostmanRunSettings.MaxDepth; i++)
        {
            context.Variables.Add(new PostmanVariable { Key = $"v{i}", Value = i == PostmanRunSettings.MaxDepth - 1 ? "done" : $"{{{{v{i + 1}}}}}" });
        }

        // Act & Assert
        Assert.Equal("done", context.ResolveVariables("{{v0}}"));

        // Arrange
        context.Variables.Add(new PostmanVariable { Key = "start", Value = "{{v0}}" });

        // Act & Assert
        var error = Assert.Throws<InvalidOperationException>(() => context.ResolveVariables("{{start}}"));
        Assert.Equal("Postman variable expansion exceeded the maximum depth.", error.Message);
    }

    [Fact]
    public void ResolveVariables_SupportsDynamicVariables()
    {
        // Arrange
        var context = new PostmanExecutionContext();

        // Act & Assert
        Assert.True(Guid.TryParse(context.ResolveVariables("{{$guid}}"), out _));
        Assert.True(Guid.TryParse(context.ResolveVariables("{{$randomUUID}}"), out _));
        Assert.True(long.TryParse(context.ResolveVariables("{{$timestamp}}"), out var timestamp));
        Assert.InRange(timestamp, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 10, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 10);
        Assert.True(DateTime.TryParse(context.ResolveVariables("{{$isoTimestamp}}"), out _));
        Assert.True(int.TryParse(context.ResolveVariables("{{$randomInt}}"), out var random));
        Assert.InRange(random, 0, 1000);
    }
}