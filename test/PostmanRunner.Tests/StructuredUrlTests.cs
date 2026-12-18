using System.Text.Json;
using PostmanRunner.Schema;

namespace PostmanRunner.Tests;

public class StructuredUrlTests
{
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
}
