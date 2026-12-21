using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using PostmanRunner.Exceptions;
using PostmanRunner.Models;
using PostmanRunner.Schema;

namespace PostmanRunner;

internal sealed class PostmanCollectionRunner(
    IHttpClientFactory httpClientFactory,
    ILogger<PostmanCollectionRunner> logger) : IPostmanCollectionRunner
{
    public const string HttpClientName = "PostmanRunner";

    public async Task<PostmanCollectionResult> RunAsync(
        string collectionPath,
        string environmentPath,
        string? folderName = null,
        PostmanRunSettings? settings = null,
        IProgress<PostmanRunnerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var collectionJson = await File.ReadAllTextAsync(collectionPath, cancellationToken);
        var environmentJson = await File.ReadAllTextAsync(environmentPath, cancellationToken);

        return await RunJsonAsync(collectionJson, environmentJson, folderName, settings, progress, cancellationToken);
    }

    public Task<PostmanCollectionResult> RunJsonAsync(
        string collectionJson,
        string? environmentJson,
        string? folderName = null,
        PostmanRunSettings? settings = null,
        IProgress<PostmanRunnerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var collection = PostmanCollection.FromJson(collectionJson)
            ?? throw new InvalidOperationException("Invalid Postman collection.");

        var environment = string.IsNullOrWhiteSpace(environmentJson)
            ? null
            : PostmanCollection.EnvironmentFromJson(environmentJson)
                ?? throw new InvalidOperationException("Invalid Postman environment.");

        return RunAsync(collection, environment, folderName, settings, progress, cancellationToken);
    }

    public async Task<PostmanCollectionResult> RunAsync(
        PostmanCollection collection,
        PostmanEnvironment? environment,
        string? folderName = null,
        PostmanRunSettings? settings = null,
        IProgress<PostmanRunnerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        if (folderName is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(folderName);
        }

        cancellationToken.ThrowIfCancellationRequested();

        settings ??= new PostmanRunSettings();

        ArgumentOutOfRangeException.ThrowIfLessThan(settings.DelayBetweenRequests, TimeSpan.Zero);

        var selectedFolders = collection.Item?
            .Where(x => x.Item is not null &&
                (folderName is null || string.Equals(x.Name, folderName, StringComparison.OrdinalIgnoreCase)))
            .ToArray() ?? [];

        if (folderName is not null && selectedFolders.Length == 0)
        {
            throw new InvalidOperationException($"Folder '{folderName}' was not found in the Postman collection.");
        }

        var stopwatch = Stopwatch.StartNew();

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["Collection"] = collection.Info?.Name ?? "Collection",
            ["Folder"] = folderName ?? "All folders",
            ["Environment"] = environment?.Name ?? "Default"
        });

        logger.LogInformation(
            "Starting {FolderSelection} from collection {Collection} in environment {Environment}.",
            folderName ?? "all folders", collection.Info?.Name, environment?.Name);

        try
        {
            using var httpClient = httpClientFactory.CreateClient(HttpClientName);

            using var sandbox = new PostmanSandbox(httpClient, settings.WaitForEventTimeout);
            var context = new PostmanExecutionContext(environment, collection.Variable);

            var result = new PostmanCollectionResult
            {
                Name = collection.Info?.Name ?? "Collection"
            };

            var collectionScripts = ReadEvents(collection.Event, result.Name);
            var progressTracker = progress is null
                ? null
                : new RequestProgressTracker(progress, CountRequests(selectedFolders));

            await RunItemsAsync(
                selectedFolders, collectionScripts, result.Name,
                sandbox, context, result, httpClient, settings, progressTracker, cancellationToken);

            result.Duration = stopwatch.Elapsed;
            result.Environment = context.Environment.ToList();
            result.CollectionVariables = context.CollectionVariables.ToList();

            logger.LogInformation(
                "Completed {FolderSelection} in {Duration:F0} ms. " +
                "Requests: {Requests}, passed: {PassedRequests}, failed: {FailedRequests}. " +
                "Assertions: {Assertions}, passed: {PassedAssertions}, failed: {FailedAssertions}, skipped: {SkippedAssertions}.",
                folderName ?? "all folders",
                result.Duration.TotalMilliseconds,
                result.TotalRequests,
                result.SuccessfulRequests,
                result.FailedRequests,
                result.TotalAssertions,
                result.SuccessfulAssertions,
                result.FailedAssertions,
                result.SkippedAssertions);

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Execution of {FolderSelection} was cancelled.", folderName ?? "all folders");
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Execution of {FolderSelection} failed.", folderName ?? "all folders");
            throw;
        }
    }

    private async Task RunItemsAsync(
        IReadOnlyList<PostmanItems> items,
        IReadOnlyList<ScriptDefinition> inheritedScripts,
        string parentPath,
        PostmanSandbox sandbox,
        PostmanExecutionContext context,
        PostmanCollectionResult collectionResult,
        HttpClient httpClient,
        PostmanRunSettings settings,
        RequestProgressTracker? progressTracker,
        CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var name = item.Name ?? "Unnamed";
            var path = $"{parentPath}/{name}";

            var scripts = inheritedScripts.Concat(ReadEvents(item.Event, name)).ToArray();

            if (item.Item is not null)
            {
                logger.LogDebug("Processing folder {Folder}.", path);

                await RunItemsAsync(
                    item.Item, scripts, path, sandbox, context,
                    collectionResult, httpClient, settings, progressTracker, cancellationToken);

                continue;
            }

            if (item.Request is not { } requestUnion)
            {
                continue;
            }

            var request = GetRequest(requestUnion);

            var progressIndex = progressTracker?.NextIndex() ?? 0;
            var result = await RunRequestAsync(
                name, path, request, scripts, sandbox, context,
                progressTracker?.Progress,
                progressIndex,
                progressTracker?.MaxRequests ?? 0,
                cancellationToken);

            collectionResult.Requests.Add(result);

            if (settings.DelayBetweenRequests > TimeSpan.Zero)
            {
                logger.LogDebug("Waiting {Delay} ms after request {Request}.",
                    settings.DelayBetweenRequests.TotalMilliseconds, name);

                await Task.Delay(settings.DelayBetweenRequests, cancellationToken);
            }
        }
    }

    private async Task<PostmanRequestResult> RunRequestAsync(
        string name,
        string path,
        PostmanRequestClass request,
        IReadOnlyList<ScriptDefinition> scripts,
        PostmanSandbox sandbox,
        PostmanExecutionContext context,
        IProgress<PostmanRunnerProgress>? progress,
        int progressIndex,
        int maxRequests,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        var result = new PostmanRequestResult
        {
            Name = name,
            Path = path,
            Method = request.Method ?? "GET"
        };

        try
        {
            context.SetRequest(request);

            // Execute collection, folder and request pre-request scripts.
            foreach (var script in scripts.Where(x => x.Listen == "prerequest"))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var scriptResult = await ExecuteScriptAsync(script, sandbox, context, cancellationToken);

                result.Scripts.Add(scriptResult);

                if (scriptResult.HasScriptError)
                {
                    result.Error = $"Pre-request script failed: {scriptResult.Error}";
                    return result;
                }
            }

            // Execute the HTTP request using the modified request from the sandbox.
            using var httpRequest = context.CreateHttpRequest();

            result.Method = httpRequest.Method.Method;
            result.Url = httpRequest.RequestUri?.ToString() ?? string.Empty;

            var requestStopwatch = Stopwatch.StartNew();

            logger.LogInformation("Calling {Name}", name);
            using var requestClient = httpClientFactory.CreateClient(HttpClientName);
            using var response = await requestClient.SendAsync(httpRequest, cancellationToken);

            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            var responseTime = requestStopwatch.ElapsedMilliseconds;

            result.StatusCode = (int)response.StatusCode;
            result.ResponseBody = responseBody;

            // Make the HTTP response available to subsequent scripts.
            context.Response = PostmanResponseBuilder.CreatePostmanResponse(response, responseBody, responseTime);
            context.ResponseSize = Encoding.UTF8.GetByteCount(responseBody);

            // Execute collection, folder and request post-response scripts.
            foreach (var script in scripts.Where(x => x.Listen == "test"))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var scriptResult = await ExecuteScriptAsync(script, sandbox, context, cancellationToken);

                result.Scripts.Add(scriptResult);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (WaitForEventTimeoutException)
        {
            throw;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
        }
        finally
        {
            result.Duration = stopwatch.Elapsed;
            if (progress is not null)
            {
                progress.Report(new PostmanRunnerProgress(
                    progressIndex,
                    maxRequests,
                    result.Path,
                    result.Method,
                    result.Url));
            }
        }

        return result;
    }

    private static int CountRequests(IEnumerable<PostmanItems> items) =>
        items.Sum(item => item.Item is not null
            ? CountRequests(item.Item)
            : item.Request is not null ? 1 : 0);

    private sealed class RequestProgressTracker(IProgress<PostmanRunnerProgress> progress, int maxRequests)
    {
        private int _index;

        public IProgress<PostmanRunnerProgress> Progress { get; } = progress;

        public int MaxRequests { get; } = maxRequests;

        public int NextIndex() => ++_index;
    }

    private static PostmanRequestClass GetRequest(PostmanRequestUnion request)
    {
        if (request.RequestClass is not null)
        {
            return request.RequestClass;
        }

        if (!string.IsNullOrWhiteSpace(request.String))
        {
            return new PostmanRequestClass
            {
                Method = "GET",
                Url = new PostmanUrl
                {
                    String = request.String
                }
            };
        }

        throw new InvalidOperationException("Invalid Postman request definition.");
    }

    private static async Task<PostmanScriptResult> ExecuteScriptAsync(
        ScriptDefinition script,
        PostmanSandbox sandbox,
        PostmanExecutionContext context,
        CancellationToken cancellationToken)
    {
        var execution = await sandbox.ExecuteScriptAsync(script.Code, context.ToJson(), script.Listen, cancellationToken);

        context.ApplyResult(execution.Result);

        return new PostmanScriptResult
        {
            Source = script.Source,
            Listen = script.Listen,
            Error = execution.Error,
            ConsoleEvents = execution.ConsoleEvents,
            Assertions = execution.Assertions
        };
    }

    private static List<ScriptDefinition> ReadEvents(
        IReadOnlyList<PostmanEvent>? events,
        string source)
    {
        var result = new List<ScriptDefinition>();

        foreach (var entry in events ?? [])
        {
            if (entry.Disabled == true)
            {
                continue;
            }

            if (entry.Listen is not ("prerequest" or "test"))
            {
                continue;
            }

            if (entry.Script is not { } script)
            {
                continue;
            }

            var code = GetScriptCode(script);

            if (string.IsNullOrWhiteSpace(code))
            {
                continue;
            }

            result.Add(new ScriptDefinition(source, entry.Listen, code));
        }

        return result;
    }

    private static string GetScriptCode(PostmanScript script)
    {
        if (script.Exec is not { } exec)
        {
            return string.Empty;
        }

        if (exec.String is not null)
        {
            return exec.String;
        }

        return exec.StringArray is not null
            ? string.Join("\n", exec.StringArray)
            : string.Empty;
    }

    private sealed record ScriptDefinition(string Source, string Listen, string Code);
}