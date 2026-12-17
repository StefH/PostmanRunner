using PostmanRunner.Schema;

namespace PostmanRunner;

internal static class PostmanResponseBuilder
{
    internal static PostmanResponseClass CreatePostmanResponse(
        HttpResponseMessage response,
        string responseBody,
        long responseTime)
    {
        var headers = response.Headers
            .Concat(response.Content.Headers)
            .SelectMany(x => x.Value.Select(value => new PostmanHeaderElement
            {
                Header = new PostmanHeader
                {
                    Key = x.Key,
                    Value = value
                }
            }))
            .ToList();

        return new PostmanResponseClass
        {
            Code = (int)response.StatusCode,
            Status = response.ReasonPhrase ?? string.Empty,
            Body = responseBody,
            Header = new PostmanHeaders
            {
                AnythingArray = headers
            },
            ResponseTime = new PostmanResponseTime
            {
                Double = responseTime
            }
        };
    }
}
