using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using PostmanRunner.Extensions;
using Spectre.Console.Cli;

namespace PostmanRunner.Tool;

public sealed class RunCommand : AsyncCommand<RunCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<collection>")]
        [Description("Path to the Postman collection JSON file.")]
        public string Collection { get; init; } = string.Empty;

        [CommandArgument(1, "[folderName]")]
        [Description("Optional name of a top-level collection folder. Runs all top-level folders when omitted.")]
        public string? FolderName { get; init; }

        [CommandOption("-e|--environment <path>")]
        [Description("Path to an optional Postman environment JSON file.")]
        public string? Environment { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        using var services = new ServiceCollection()
            .AddLogging()
            .AddPostmanRunner()
            .BuildServiceProvider();

        var collectionJson = await File.ReadAllTextAsync(settings.Collection, cancellationToken);
        var environmentJson = settings.Environment is null
            ? null
            : await File.ReadAllTextAsync(settings.Environment, cancellationToken);
        if (settings.Environment is not null && string.IsNullOrWhiteSpace(environmentJson))
        {
            throw new InvalidOperationException("The Postman environment file is empty.");
        }

        var runner = services.GetRequiredService<IPostmanCollectionRunner>();
        var result = await runner.RunJsonAsync(collectionJson, environmentJson, settings.FolderName, cancellationToken: cancellationToken);

        foreach (var request in result.Requests)
        {
            Console.WriteLine($"{(request.Success ? "PASS" : "FAIL")} {request.Path}");
            if (!string.IsNullOrEmpty(request.Error))
            {
                Console.Error.WriteLine($"  {request.Error}");
            }

            foreach (var script in request.Scripts)
            {
                if (!string.IsNullOrEmpty(script.Error))
                {
                    Console.Error.WriteLine($"  {script.Listen} script: {script.Error}");
                }

                foreach (var assertion in script.Assertions.Where(x => x.Failed))
                {
                    Console.Error.WriteLine($"  Assertion '{assertion.Name}' failed: {assertion.Error?.Message}");
                }
            }
        }

        Console.WriteLine($"Requests: {result.TotalRequests}, passed: {result.SuccessfulRequests}, failed: {result.FailedRequests}");
        Console.WriteLine($"Assertions: {result.TotalAssertions}, passed: {result.SuccessfulAssertions}, failed: {result.FailedAssertions}, skipped: {result.SkippedAssertions}");
        return result.Success ? 0 : 1;
    }
}
