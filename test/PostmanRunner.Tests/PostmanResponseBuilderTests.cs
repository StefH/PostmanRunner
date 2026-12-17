using System.Net;

namespace PostmanRunner.Tests;

public class PostmanResponseBuilderTests
{
    [Fact]
    public void CreatePostmanResponse_MapsStatusBodyTimeAndAllHeaders()
    {
        // Arrange
        using var response = new HttpResponseMessage(HttpStatusCode.Created)
        {
            ReasonPhrase = "Created custom",
            Content = new StringContent("original")
        };
        response.Headers.TryAddWithoutValidation("X-Response", ["first", "second"]);
        response.Content.Headers.TryAddWithoutValidation("X-Content", "content-value");

        // Act
        var result = PostmanResponseBuilder.CreatePostmanResponse(response, "body text", 123);

        // Assert
        Assert.Equal(201, result.Code);
        Assert.Equal("Created custom", result.Status);
        Assert.Equal("body text", result.Body);
        Assert.Equal(123, result.ResponseTime!.Value.Double);

        var headers = result.Header!.Value.AnythingArray!;
        Assert.Equal(["first", "second"], headers.Where(x => x.Header?.Key == "X-Response").Select(x => x.Header!.Value));
        Assert.Equal("content-value", Assert.Single(headers, x => x.Header?.Key == "X-Content").Header!.Value);
    }
}