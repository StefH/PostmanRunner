using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PostmanRunner.Extensions;
using PostmanRunner.Models;
using Spectre.Console;
using Spectre.Console.Cli;

namespace PostmanRunner.Tool;

public sealed class RunCommand : AsyncCommand<RunCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<collection>")]
        [Description("Path to the Postman collection JSON file.")]
        public required string Collection { get; init; }

        [CommandArgument(1, "[folderName]")]
        [Description("Optional name of a top-level collection folder. Runs all top-level folders when omitted.")]
        public string? FolderName { get; init; }

        [CommandOption("-e|--environment <path>")]
        [Description("Path to an optional Postman environment JSON file.")]
        public string? Environment { get; init; }

        [CommandOption("--delay-between-requests-ms <milliseconds>")]
        [Description("Delay between requests in milliseconds (default: 500).")]
        public int? DelayBetweenRequestsMilliseconds { get; init; }

        [CommandOption("--wait-for-event-timeout-ms <milliseconds>")]
        [Description("Maximum time to wait for Postman sandbox events in milliseconds (default: 10000).")]
        public int? WaitForEventTimeoutMilliseconds { get; init; }

        [CommandOption("-l|--logging <level>")]
        [Description("Enable console logging at the specified ILogger level: Trace, Debug, Information, Warning, Error, Critical, or None.")]
        public LogLevel? Logging { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        using var services = new ServiceCollection()
            .AddLogging(logging =>
            {
                if (settings.Logging is { } level)
                {
                    logging.AddConsole().SetMinimumLevel(level);
                }
            })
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

        ArgumentOutOfRangeException.ThrowIfNegative(settings.DelayBetweenRequestsMilliseconds ?? 0);
        ArgumentOutOfRangeException.ThrowIfNegative(settings.WaitForEventTimeoutMilliseconds ?? 0);

        var defaultSettings = new PostmanRunSettings();
        var runSettings = new PostmanRunSettings
        {
            DelayBetweenRequests = settings.DelayBetweenRequestsMilliseconds is { } delay
                ? TimeSpan.FromMilliseconds(delay)
                : defaultSettings.DelayBetweenRequests,
            WaitForEventTimeout = settings.WaitForEventTimeoutMilliseconds is { } timeout
                ? TimeSpan.FromMilliseconds(timeout)
                : defaultSettings.WaitForEventTimeout
        };

        AnsiConsole.MarkupLine($"[aqua]Running collection[/] '{Markup.Escape(settings.Collection)}' with environment '{Markup.Escape(settings.Environment ?? "none")}' and folder '{Markup.Escape(settings.FolderName ?? "all")}'...");
        AnsiConsole.MarkupLine("[grey]Using settings:[/]");
        AnsiConsole.MarkupLine($"  [grey]DelayBetweenRequests:[/] {runSettings.DelayBetweenRequests.TotalMilliseconds} ms");
        AnsiConsole.MarkupLine($"  [grey]WaitForEventTimeout:[/] {runSettings.WaitForEventTimeout.TotalMilliseconds} ms");

        var runner = services.GetRequiredService<IPostmanCollectionRunner>();
        var result = await AnsiConsole.Progress()
            .Columns(
                new TaskDescriptionColumn(),
                new ProgressBarColumn(),
                new PercentageColumn(),
                new SpinnerColumn())
            .StartAsync(async context =>
            {
                var task = context.AddTask("Initializing PostmanCollectionRunner and PostmanSandbox").IsIndeterminate();
                var progress = new SynchronousProgress<PostmanRunnerProgress>(request =>
                {
                    task.Description = Markup.Escape($"{request.Index}/{request.MaxRequests} {request.HttpVerb} {request.Url} ({request.Path})");
                    task.MaxValue = request.MaxRequests;
                    task.IsIndeterminate(false);
                    task.Value = request.Index;
                });

                var runResult = await runner.RunJsonAsync(
                    collectionJson, environmentJson, settings.FolderName, runSettings, progress, cancellationToken);

                if (task.IsIndeterminate)
                {
                    task.IsIndeterminate(false);
                    task.MaxValue = 1;
                    task.Value = 1;
                }
                else
                {
                    task.Value = task.MaxValue;
                }

                return runResult;
            });

        foreach (var request in result.Requests)
        {
            var requestColor = request.Success ? "green" : "red";
            var requestStatus = request.Success ? "PASS" : "FAIL";
            AnsiConsole.MarkupLine($"[{requestColor}]{requestStatus}[/] {Markup.Escape(request.Path)}");
            if (!string.IsNullOrEmpty(request.Error))
            {
                AnsiConsole.MarkupLine($"  [red]{Markup.Escape(request.Error)}[/]");
            }

            foreach (var script in request.Scripts)
            {
                if (!string.IsNullOrEmpty(script.Error))
                {
                    AnsiConsole.MarkupLine($"  [red]{Markup.Escape(script.Listen)} script: {Markup.Escape(script.Error)}[/]");
                }

                foreach (var assertion in script.Assertions.Where(x => x.Failed))
                {
                    var errorMessage = Markup.Escape(assertion.Error?.Message ?? "No error details");
                    AnsiConsole.MarkupLine($"  [red]Assertion '{Markup.Escape(assertion.Name)}' failed: {errorMessage}[/]");
                }
            }
        }

        AnsiConsole.MarkupLine($"[bold]Requests:[/] {result.TotalRequests}, [green]passed: {result.SuccessfulRequests}[/], [red]failed: {result.FailedRequests}[/]");
        AnsiConsole.MarkupLine($"[bold]Assertions:[/] {result.TotalAssertions}, [green]passed: {result.SuccessfulAssertions}[/], [red]failed: {result.FailedAssertions}[/], [yellow]skipped: {result.SkippedAssertions}[/]");

        return result.Success ? 0 : 1;
    }

    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
