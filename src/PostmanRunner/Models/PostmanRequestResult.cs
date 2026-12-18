namespace PostmanRunner.Models;

public sealed class PostmanRequestResult
{
    public required string Name { get; init; }

    public required string Path { get; init; }

    public string Method { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    public int? StatusCode { get; set; }

    public string? ResponseBody { get; set; }

    public string? Error { get; set; }

    public TimeSpan Duration { get; set; }

    public List<PostmanScriptResult> Scripts { get; } = [];

    public IEnumerable<PostmanAssertionResult> Assertions => Scripts.SelectMany(x => x.Assertions);

    public bool Success => string.IsNullOrEmpty(Error) && StatusCode.HasValue && Scripts.All(x => x.Success);
}