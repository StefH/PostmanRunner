using System.Text.Json;
using PostmanRunner.Schema;

namespace PostmanRunner.Tests;

public partial class PostmanExecutionContextTests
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
    public void CreateHttpRequest_StructuredQuery_EncodesComponentsAndPreservesEscapes(string key, string value, string expectedQuery)
    {
        // Arrange
        var context = CreateContext([new PostmanQueryParam { Key = key, Value = value }], CreateEnvironment());

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal(expectedQuery, request.RequestUri!.Query);
    }

    [Fact]
    public void CreateHttpRequest_StructuredQuery_PreservesOrderDuplicatesAndKeyOnlyParameters()
    {
        // Arrange
        var context = CreateContext(
        [
            new PostmanQueryParam { Key = "flag name", Value = null },
            new PostmanQueryParam { Key = "empty", Value = "" },
            new PostmanQueryParam { Key = "skip", Value = "no", Disabled = true },
            new PostmanQueryParam { Key = "q", Value = "one&two" },
            new PostmanQueryParam { Key = "q", Value = "three" }
        ]);

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("?flag%20name&empty=&q=one%26two&q=three", request.RequestUri!.Query);
    }

    [Fact]
    public void CreateHttpRequest_StructuredQuery_EncodesEscapedValuesWithoutAddingParameters()
    {
        // Arrange
        var context = CreateContext([new PostmanQueryParam { Key = "search%20key", Value = "a%20b&{{value}}" }], CreateEnvironment());

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        var query = request.RequestUri!.Query;
        Assert.Equal("?search%20key=a%20b%26A%26B%20%2520", query);
        var parameter = Assert.Single(query[1..].Split('&'));
        var components = parameter.Split('=', 2);
        Assert.Equal("search key", Uri.UnescapeDataString(components[0]));
        Assert.Equal("a b&A&B %20", Uri.UnescapeDataString(components[1]));
    }

    [Fact]
    public void CreateHttpRequest_StructuredQueryWithUndefinedVariableThrows()
    {
        // Arrange
        var context = CreateContext([new PostmanQueryParam { Key = "q", Value = "{{missing}}" }]);

        // Act & Assert
        var error = Assert.Throws<InvalidOperationException>(context.CreateHttpRequest);
        Assert.Equal("Postman variable 'missing' is not defined.", error.Message);
    }

    [Theory]
    [InlineData("https://example.com/api", "https://example.com/api")]
    [InlineData("{{scheme}}://example.com/api", "https://example.com/api")]
    [InlineData("{{googleBaseUrl}}/api", "https://example.com/api")]
    public void CreateHttpRequest_RecoversMissingProtocolFromRaw(string raw, string expected)
    {
        // Arrange
        var context = CreateContext(raw, null, ["example", "com"], ["api"]);
        context.Variables.Add(new PostmanVariable { Key = "scheme", Value = "https" });
        context.Variables.Add(new PostmanVariable { Key = "googleBaseUrl", Value = "https://old.example" });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal(expected, request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void CreateHttpRequest_RawSchemePreservesModifiedComponents()
    {
        // Arrange
        var context = CreateContext("https://old.example/{{obsolete}}?old=1", null, ["new", "example"], ["changed"]);
        context.Request.Url!.Value.UrlClass!.Port = "8443";
        context.Request.Url!.Value.UrlClass!.Query = [new PostmanQueryParam { Key = "q", Value = "a&b" }];

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("https://new.example:8443/changed?q=a%26b", request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void CreateHttpRequest_AbsoluteHostIgnoresStaleRawProtocol()
    {
        // Arrange
        var context = CreateContext("{{missing}}://old.example/api", null, ["{{googleBaseUrl}}"], ["changed"]);
        context.Variables.Add(new PostmanVariable { Key = "googleBaseUrl", Value = "https://new.example" });

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("https://new.example/changed", request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void CreateHttpRequest_ExplicitProtocolTakesPrecedenceOverRaw()
    {
        // Arrange
        var context = CreateContext("https://old.example/api", "http", ["new", "example"], ["changed"]);

        // Act
        using var request = context.CreateHttpRequest();

        // Assert
        Assert.Equal("http://new.example/changed", request.RequestUri!.AbsoluteUri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("relative/path")]
    public void CreateHttpRequest_NoUsableProtocol_RejectsInvalidUrl(string? raw)
    {
        // Arrange
        var context = CreateContext(raw, null, ["example", "com"], ["api"]);

        // Act & Assert
        Assert.Throws<InvalidOperationException>(context.CreateHttpRequest);
    }

    private static PostmanExecutionContext CreateContext(string? raw, string? protocol, string[] host, string[] path)
    {
        var json = JsonSerializer.Serialize(new { method = "GET", url = new { raw, protocol, host, path } });
        return new PostmanExecutionContext
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(json, PostmanConverter.Settings)!
        };
    }

    private static PostmanExecutionContext CreateContext(PostmanQueryParam[] query, PostmanEnvironment? environment = null)
    {
        var requestJson = JsonSerializer.Serialize(new
        {
            method = "GET",
            url = new
            {
                protocol = "https",
                host = new[] { "example", "com" },
                path = new[] { "query" },
                query
            }
        });

        return new PostmanExecutionContext(environment)
        {
            Request = JsonSerializer.Deserialize<PostmanRequestClass>(requestJson, PostmanConverter.Settings)!
        };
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
}