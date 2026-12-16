using System.Text.Json.Serialization;

namespace PostmanRunner.Models;

public sealed class PostmanAssertionResult
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("index")]
    public int Index { get; init; }

    [JsonPropertyName("passed")]
    public bool Passed { get; init; }

    [JsonPropertyName("skipped")]
    public bool Skipped { get; init; }

    [JsonPropertyName("async")]
    public bool Async { get; init; }

    [JsonPropertyName("error")]
    public PostmanAssertionError? Error { get; init; }

    [JsonIgnore]
    public bool Success => Passed && Error is null;

    [JsonIgnore]
    public bool Failed => !Skipped && !Success;
}