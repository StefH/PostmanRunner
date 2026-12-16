using System.Text.Json;
using System.Text.Json.Serialization;

namespace PostmanRunner.Models;

public sealed class PostmanSandboxEvent
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("args")]
    public List<JsonElement> Arguments { get; init; } = [];

    public T? GetArgument<T>(int index, JsonSerializerOptions? options = null)
    {
        if (index < 0 || index >= Arguments.Count)
        {
            return default;
        }

        var argument = Arguments[index];

        if (argument.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return default;
        }

        return argument.Deserialize<T>(options);
    }
}