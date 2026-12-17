using System.Text.Json;
using System.Text.Json.Nodes;
using PostmanRunner.Models;
using PostmanRunner.Schema;

namespace PostmanRunner;

public sealed partial class PostmanExecutionContext
{
    public List<PostmanVariable> Environment { get; private set; }

    public List<PostmanVariable> CollectionVariables { get; private set; }

    public List<PostmanVariable> Globals { get; private set; }

    public List<PostmanVariable> Variables { get; private set; } = [];

    public Dictionary<string, object?> IterationData { get; set; } = [];

    public PostmanRequestClass Request { get; set; } = new();

    public PostmanResponseClass? Response { get; set; }

    public long? ResponseSize { get; set; }

    public PostmanExecutionContext(
        PostmanEnvironment? environment = null,
        IEnumerable<PostmanVariable>? collectionVariables = null,
        IEnumerable<PostmanVariable>? globals = null)
    {
        Environment = environment?.Variables?
            .Where(x => x.Enabled != false)
            .Select(x => new PostmanVariable
            {
                Key = x.Key,
                Value = x.Value,
                Type = PostmanVariableType.Any
            })
            .ToList() ?? [];

        CollectionVariables = CloneVariables(collectionVariables);
        Globals = CloneVariables(globals);
    }

    public JsonObject ToJson()
    {
        var context = new JsonObject
        {
            ["environment"] = ToJsonNode(Environment),
            ["collectionVariables"] = ToJsonNode(CollectionVariables),
            ["globals"] = ToJsonNode(Globals),
            ["_variables"] = ToJsonNode(Variables),
            ["data"] = ToJsonNode(IterationData),
            ["request"] = ToJsonNode(Request)
        };

        if (Response is not null)
        {
            var response = ToJsonNode(Response)!.AsObject();

            if (ResponseSize.HasValue)
            {
                response["responseSize"] = ResponseSize.Value;
            }

            context["response"] = response;
        }

        return context;
    }

    public void ApplyResult(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        Environment = ReadVariables(result, "environment", Environment);
        CollectionVariables = ReadVariables(result, "collectionVariables", CollectionVariables);
        Globals = ReadVariables(result, "globals", Globals);
        Variables = ReadVariables(result, "_variables", Variables);

        if (result.TryGetProperty("request", out var request) &&
            request.ValueKind == JsonValueKind.Object)
        {
            Request = request.Deserialize<PostmanRequestClass>(PostmanConverter.Settings)
                ?? throw new InvalidOperationException("Unable to deserialize the modified Postman request.");
        }
    }

    public string? GetVariable(string key)
    {
        return FindVariable(Variables, key)
            ?? FindIterationDataVariable(key)
            ?? FindVariable(Environment, key)
            ?? FindVariable(CollectionVariables, key)
            ?? FindVariable(Globals, key);
    }

    public string ResolveVariables(string input)
    {
        var resolving = new HashSet<string>(StringComparer.Ordinal);

        string Expand(string text) => Constants.VariableRegex().Replace(text, match =>
        {
            var key = match.Groups[1].Value;

            if (resolving.Count >= PostmanRunSettings.MaxDepth)
            {
                throw new InvalidOperationException("Postman variable expansion exceeded the maximum depth.");
            }

            if (!resolving.Add(key))
            {
                throw new InvalidOperationException($"Cyclic Postman variable reference '{key}'.");
            }

            try
            {
                return key switch
                {
                    "$guid" => Guid.NewGuid().ToString(),
                    "$randomUUID" => Guid.NewGuid().ToString(),
                    "$timestamp" => DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
                    "$isoTimestamp" => DateTime.UtcNow.ToString("O"),
                    "$randomInt" => Random.Shared.Next(0, 1001).ToString(),

                    _ => Expand(GetVariable(key) ?? throw new InvalidOperationException($"Postman variable '{key}' is not defined."))
                };
            }
            finally
            {
                resolving.Remove(key);
            }
        });

        return Expand(input);
    }

    public void SetRequest(PostmanRequestClass request)
    {
        ArgumentNullException.ThrowIfNull(request);

        Request = Clone(request);
        Response = null;
        ResponseSize = null;
    }

    private string? FindIterationDataVariable(string key)
    {
        return IterationData.TryGetValue(key, out var value)
            ? GetStringValue(value)
            : null;
    }

    private static string? FindVariable(IEnumerable<PostmanVariable> variables, string key)
    {
        var variable = variables.LastOrDefault(x =>
            x.Disabled != true &&
            string.Equals(x.Key ?? x.Id, key, StringComparison.Ordinal));

        return variable is null
            ? null
            : GetStringValue(variable.Value) ?? string.Empty;
    }

    private static string? GetStringValue(object? value)
    {
        return value switch
        {
            null => null,
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            JsonElement element => element.GetRawText(),
            string text => text,

            _ => JsonSerializer.Serialize(value, PostmanConverter.Settings)
        };
    }

    private static List<PostmanVariable> ReadVariables(
        JsonElement result,
        string name,
        List<PostmanVariable> currentValues)
    {
        if (!result.TryGetProperty(name, out var scope))
        {
            return currentValues;
        }

        if (scope.ValueKind != JsonValueKind.Object ||
            !scope.TryGetProperty("values", out var values) ||
            values.ValueKind != JsonValueKind.Array)
        {
            return currentValues;
        }

        return values.Deserialize<List<PostmanVariable>>(PostmanConverter.Settings) ?? [];
    }

    private static List<PostmanVariable> CloneVariables(IEnumerable<PostmanVariable>? variables)
    {
        if (variables is null)
        {
            return [];
        }

        return Clone(variables.Where(x => x.Disabled != true).ToList());
    }

    private static T Clone<T>(T value)
    {
        var json = JsonSerializer.SerializeToElement(value, PostmanConverter.Settings);

        return json.Deserialize<T>(PostmanConverter.Settings)
            ?? throw new InvalidOperationException($"Unable to clone '{typeof(T).Name}'.");
    }

    private static JsonNode? ToJsonNode<T>(T value)
    {
        return JsonSerializer.SerializeToNode(value, PostmanConverter.Settings);
    }
}