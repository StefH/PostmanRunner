namespace PostmanRunner.Models;

public sealed class PostmanScriptResult
{
    public required string Source { get; init; }

    public required string Listen { get; init; }

    public string? Error { get; init; }

    public PostmanSandboxEvent[] ConsoleEvents { get; init; } = [];

    public PostmanAssertionResult[] Assertions { get; init; } = [];

    public bool HasScriptError => !string.IsNullOrEmpty(Error);

    public bool Success => !HasScriptError && Assertions.All(x => x.Success || x.Skipped);

    public int TotalAssertions => Assertions.Length;

    public int PassedAssertions => Assertions.Count(x => x.Success && !x.Skipped);

    public int FailedAssertions => Assertions.Count(x => x.Failed);

    public int SkippedAssertions => Assertions.Count(x => x.Skipped);
}