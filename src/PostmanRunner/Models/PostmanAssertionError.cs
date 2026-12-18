using System.Text.Json;
using System.Text.Json.Serialization;

namespace PostmanRunner.Models;

public sealed class PostmanAssertionError
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("stack")]
    public string? StackTrace { get; init; }

    [JsonPropertyName("operator")]
    public string? Operator { get; init; }

    [JsonPropertyName("showDiff")]
    public bool ShowDiff { get; init; }

    [JsonPropertyName("actual")]
    public JsonElement? Actual { get; init; }

    [JsonPropertyName("expected")]
    public JsonElement? Expected { get; init; }
}