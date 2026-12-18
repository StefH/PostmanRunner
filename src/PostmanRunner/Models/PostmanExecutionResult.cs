using System.Text.Json;

namespace PostmanRunner.Models;

public sealed class PostmanExecutionResult
{
    public required string ExecutionId { get; init; }

    public bool Success { get; init; }

    public string Error { get; init; } = string.Empty;

    public JsonElement Result { get; init; }

    public PostmanSandboxEvent[] ConsoleEvents { get; init; } = [];

    public PostmanSandboxEvent[] Events { get; init; } = [];

    public PostmanAssertionResult[] Assertions =>
        Events
            .Where(x => x.Name == $"execution.assertion.{ExecutionId}")
            .SelectMany(x => x.GetArgument<List<PostmanAssertionResult>>(1) ?? [])
            .GroupBy(x => x.Index)
            .Select(x => x.Last())
            .OrderBy(x => x.Index)
            .ToArray();
}