using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using PostmanRunner.Exceptions;
using PostmanRunner.Models;
using PostmanRunner.Schema;

namespace PostmanRunner;

internal sealed partial class PostmanCollectionRunner(
    IHttpClientFactory httpClientFactory,
    ILogger<PostmanCollectionRunner> logger) : IPostmanCollectionRunner
{
    public const string HttpClientName = "PostmanRunner";

    public async Task<PostmanCollectionResult> RunAsync(
        string collectionPath,
        string environmentPath,
        string apiName,
        PostmanRunSettings? settings = null,
        CancellationToken cancellationToken = default)
    {
        var collectionJson = await File.ReadAllTextAsync(collectionPath, cancellationToken);
        var environmentJson = await File.ReadAllTextAsync(environmentPath, cancellationToken);

        return await RunJsonAsync(collectionJson, environmentJson, apiName, settings, cancellationToken);
    }

    public Task<PostmanCollectionResult> RunJsonAsync(
        string collectionJson,
        string? environmentJson,
        string apiName,
        PostmanRunSettings? settings = null,
        CancellationToken cancellationToken = default)
    {
        var collection = PostmanCollection.FromJson(collectionJson)
            ?? throw new InvalidOperationException("Invalid Postman collection.");

        var environment = string.IsNullOrWhiteSpace(environmentJson)
            ? null
            : PostmanCollection.EnvironmentFromJson(environmentJson)
                ?? throw new InvalidOperationException("Invalid Postman environment.");

        return RunAsync(collection, environment, apiName, settings, cancellationToken);
    }

    public async Task<PostmanCollectionResult> RunAsync(
        PostmanCollection collection,
        PostmanEnvironment? environment,
        string apiName,
        PostmanRunSettings? settings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiName);

        cancellationToken.ThrowIfCancellationRequested();

        settings ??= new PostmanRunSettings();

        ArgumentOutOfRangeException.ThrowIfLessThan(settings.DelayBetweenRequests, TimeSpan.Zero);

        var selectedApi = collection.Item?.SingleOrDefault(x =>
            x.Item is not null &&
            string.Equals(x.Name, apiName, StringComparison.OrdinalIgnoreCase));

        if (selectedApi is null)
        {
            throw new InvalidOperationException($"API '{apiName}' was not found in the Postman collection.");
        }

        var stopwatch = Stopwatch.StartNew();

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["Collection"] = collection.Info?.Name ?? "Collection",
            ["Api"] = apiName,
            ["Environment"] = environment?.Name ?? "Default"
        });

        logger.LogInformation(
            "Starting API {Api} from collection {Collection} in environment {Environment}.",
            apiName, collection.Info?.Name, environment?.Name);

        try
        {
            using var httpClient = httpClientFactory.CreateClient(HttpClientName);

            var sandbox = new PostmanSandbox(httpClient, settings.WaitForEventTimeout);
            var context = new PostmanExecutionContext(environment, collection.Variable);

            var result = new PostmanCollectionResult
            {
                Name = collection.Info?.Name ?? "Collection"
            };

            var collectionScripts = ReadEvents(collection.Event, result.Name);

            await RunItemsAsync(
                [selectedApi], collectionScripts, result.Name,
                sandbox, context, result, httpClient, settings, cancellationToken);

            result.Duration = stopwatch.Elapsed;
            result.Environment = context.Environment.ToList();
            result.CollectionVariables = context.CollectionVariables.ToList();

            logger.LogInformation(
                "Completed API {Api} in {Duration:F0} ms. " +
                "Requests: {Requests}, passed: {PassedRequests}, failed: {FailedRequests}. " +
                "Assertions: {Assertions}, passed: {PassedAssertions}, failed: {FailedAssertions}, skipped: {SkippedAssertions}.",
                apiName,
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
            logger.LogWarning("Execution of API {Api} was cancelled.", apiName);
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Execution of API {Api} failed.", apiName);
            throw;
        }
    }

    private async Task RunItemsAsync(
        IEnumerable<PostmanItems> items,
        IReadOnlyList<ScriptDefinition> inheritedScripts,
        string parentPath,
        PostmanSandbox sandbox,
        PostmanExecutionContext context,
        PostmanCollectionResult collectionResult,
        HttpClient httpClient,
        PostmanRunSettings settings,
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
                    collectionResult, httpClient, settings, cancellationToken);

                continue;
            }

            if (item.Request is not { } requestUnion)
            {
                continue;
            }

            var request = GetRequest(requestUnion);

            var result = await RunRequestAsync(
                name, path, request, scripts, sandbox, context,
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

                var scriptResult = ExecuteScript(script, sandbox, context);

                result.Scripts.Add(scriptResult);

                if (scriptResult.HasScriptError)
                {
                    result.Error = $"Pre-request script failed: {scriptResult.Error}";
                    return result;
                }
            }

            // Execute the HTTP request using the modified request from the sandbox.
            using var httpRequest = CreateHttpRequest(context.Request, context);

            result.Method = httpRequest.Method.Method;
            result.Url = httpRequest.RequestUri?.ToString() ?? string.Empty;

            var requestStopwatch = Stopwatch.StartNew();

            logger.LogInformation("Calling {Name}", name);
            using var response = await httpClientFactory
                .CreateClient(HttpClientName)
                .SendAsync(httpRequest, cancellationToken);

            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            var responseTime = requestStopwatch.ElapsedMilliseconds;

            result.StatusCode = (int)response.StatusCode;
            result.ResponseBody = responseBody;

            // Make the HTTP response available to subsequent scripts.
            context.Response = CreatePostmanResponse(response, responseBody, responseTime);
            context.ResponseSize = Encoding.UTF8.GetByteCount(responseBody);

            // Execute collection, folder and request post-response scripts.
            foreach (var script in scripts.Where(x => x.Listen == "test"))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var scriptResult = ExecuteScript(script, sandbox, context);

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
        }

        return result;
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

    private static PostmanScriptResult ExecuteScript(
        ScriptDefinition script,
        PostmanSandbox sandbox,
        PostmanExecutionContext context)
    {
        var execution = sandbox.ExecuteScript(script.Code, context.ToJson(), script.Listen);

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

    internal static HttpRequestMessage CreateHttpRequest(
        PostmanRequestClass request,
        PostmanExecutionContext context)
    {
        if (request.Auth is not null && request.Auth.Type != PostmanAuthType.Noauth)
        {
            throw new NotSupportedException(
                $"Authentication type '{request.Auth.Type}' is not supported.");
        }

        var method = request.Method ?? "GET";

        if (request.Url is not { } postmanUrl)
        {
            throw new InvalidOperationException("The Postman request does not contain a URL.");
        }

        var url = ResolveVariables(GetRawUrl(postmanUrl, context), context);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException($"Invalid request URL: {url}");
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new NotSupportedException($"URL scheme '{uri.Scheme}' is not supported.");
        }

        var httpRequest = new HttpRequestMessage(new HttpMethod(method), uri);

        try
        {
            if (request.Body is { Disabled: not true } body)
            {
                httpRequest.Content = CreateHttpContent(body, context);
            }

            foreach (var header in GetHeaders(request.Header))
            {
                if (header.Disabled == true)
                {
                    continue;
                }

                var key = ResolveVariables(header.Key, context);
                var value = ResolveVariables(header.Value ?? string.Empty, context);

                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                if (httpRequest.Headers.TryAddWithoutValidation(key, value))
                {
                    continue;
                }

                httpRequest.Content ??= new ByteArrayContent([]);

                // Preserve the generated multipart boundary.
                if (httpRequest.Content is MultipartFormDataContent &&
                    string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase) &&
                    value.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                httpRequest.Content.Headers.Remove(key);

                if (!httpRequest.Content.Headers.TryAddWithoutValidation(key, value))
                {
                    throw new InvalidOperationException($"Cannot apply header '{key}'.");
                }
            }

            return httpRequest;
        }
        catch
        {
            httpRequest.Dispose();
            throw;
        }
    }

    private static IEnumerable<PostmanHeader> GetHeaders(PostmanHeaderUnion? headers)
    {
        if (headers is not { } headerUnion)
        {
            yield break;
        }

        if (headerUnion.HeaderArray is not null)
        {
            foreach (var header in headerUnion.HeaderArray)
            {
                yield return header;
            }

            yield break;
        }

        if (string.IsNullOrWhiteSpace(headerUnion.String))
        {
            yield break;
        }

        foreach (var line in headerUnion.String.Split('\n'))
        {
            var separator = line.IndexOf(':');

            if (separator <= 0)
            {
                continue;
            }

            yield return new PostmanHeader
            {
                Key = line[..separator].Trim(),
                Value = line[(separator + 1)..].Trim()
            };
        }
    }

    private static HttpContent? CreateHttpContent(
        PostmanBody body,
        PostmanExecutionContext context)
    {
        return body.Mode switch
        {
            PostmanMode.Raw => CreateRawContent(body, context),
            PostmanMode.Urlencoded => CreateUrlEncodedContent(body, context),
            PostmanMode.Formdata => CreateFormDataContent(body, context),
            PostmanMode.Graphql => CreateGraphqlContent(body, context),

            PostmanMode.File => throw new NotSupportedException("File request bodies are not supported."),

            null => null,

            _ => throw new NotSupportedException($"Body mode '{body.Mode}' is not supported.")
        };
    }

    private static StringContent CreateRawContent(
        PostmanBody body,
        PostmanExecutionContext context)
    {
        var raw = ResolveVariables(body.Raw ?? string.Empty, context);

        if (IsJsonBody(body))
        {
            if (!string.IsNullOrWhiteSpace(raw))
            {
                raw = RemoveJsonComments(raw);
            }

            return new StringContent(raw, Encoding.UTF8, "application/json");
        }

        return new StringContent(raw, Encoding.UTF8);
    }

    private static bool IsJsonBody(PostmanBody body)
    {
        return body.Options?.TryGetValue("raw", out var rawOptions) == true &&
               rawOptions is JsonElement { ValueKind: JsonValueKind.Object } element &&
               element.TryGetProperty("language", out var language) &&
               language.ValueKind == JsonValueKind.String &&
               string.Equals(language.GetString(), "json", StringComparison.OrdinalIgnoreCase);
    }

    private static string RemoveJsonComments(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip
        });

        return JsonSerializer.Serialize(document.RootElement, new JsonSerializerOptions
        {
            WriteIndented = true
        });
    }

    private static FormUrlEncodedContent CreateUrlEncodedContent(
        PostmanBody body,
        PostmanExecutionContext context)
    {
        var values = (body.Urlencoded ?? [])
            .Where(x => x.Disabled != true)
            .Select(x => new KeyValuePair<string, string>(
                ResolveVariables(x.Key, context),
                ResolveVariables(x.Value ?? string.Empty, context)));

        return new FormUrlEncodedContent(values);
    }

    private static MultipartFormDataContent CreateFormDataContent(
        PostmanBody body,
        PostmanExecutionContext context)
    {
        var content = new MultipartFormDataContent();

        try
        {
            foreach (var field in body.Formdata ?? [])
            {
                if (field.Disabled == true)
                {
                    continue;
                }

                if (string.Equals(field.Type, "file", StringComparison.OrdinalIgnoreCase))
                {
                    throw new NotSupportedException("Multipart file uploads are not supported.");
                }

                var key = ResolveVariables(field.Key, context);
                var value = ResolveVariables(field.Value ?? string.Empty, context);

                var fieldContent = new StringContent(value, Encoding.UTF8);

                try
                {
                    if (!string.IsNullOrWhiteSpace(field.ContentType))
                    {
                        fieldContent.Headers.ContentType = MediaTypeHeaderValue.Parse(
                            ResolveVariables(field.ContentType, context));
                    }

                    content.Add(fieldContent, key);
                }
                catch
                {
                    fieldContent.Dispose();
                    throw;
                }
            }

            return content;
        }
        catch
        {
            content.Dispose();
            throw;
        }
    }

    private static StringContent CreateGraphqlContent(
        PostmanBody body,
        PostmanExecutionContext context)
    {
        var graphql = body.Graphql
            ?? throw new InvalidOperationException("GraphQL request body is missing.");

        var query = graphql.TryGetValue("query", out var queryValue)
            ? ResolveVariables(queryValue?.ToString() ?? string.Empty, context)
            : string.Empty;

        JsonNode? variables = new JsonObject();

        if (graphql.TryGetValue("variables", out var variablesValue) && variablesValue is not null)
        {
            var variablesJson = variablesValue.ToString();

            if (!string.IsNullOrWhiteSpace(variablesJson))
            {
                variables = JsonNode.Parse(ResolveVariables(variablesJson, context));
            }
        }

        var payload = new JsonObject
        {
            ["query"] = query,
            ["variables"] = variables
        };

        return new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
    }

    internal static PostmanResponseClass CreatePostmanResponse(
        HttpResponseMessage response,
        string responseBody,
        long responseTime)
    {
        var headers = response.Headers
            .Concat(response.Content.Headers)
            .SelectMany(x => x.Value.Select(value => new PostmanHeaderElement
            {
                Header = new PostmanHeader
                {
                    Key = x.Key,
                    Value = value
                }
            }))
            .ToList();

        return new PostmanResponseClass
        {
            Code = (int)response.StatusCode,
            Status = response.ReasonPhrase ?? string.Empty,
            Body = responseBody,
            Header = new PostmanHeaders
            {
                AnythingArray = headers
            },
            ResponseTime = new PostmanResponseTime
            {
                Double = responseTime
            }
        };
    }

    private static string GetRawUrl(PostmanUrl url, PostmanExecutionContext context)
    {
        if (!string.IsNullOrWhiteSpace(url.String))
        {
            return url.String;
        }

        if (url.UrlClass is not { } urlClass)
        {
            throw new InvalidOperationException("Invalid Postman URL.");
        }

        // Prefer structured URL properties because the Postman sandbox may normalize the URL or modify individual URL components.
        var host = GetHost(urlClass.Host);

        if (string.IsNullOrWhiteSpace(host))
        {
            if (!string.IsNullOrWhiteSpace(urlClass.Raw))
            {
                return urlClass.Raw;
            }

            throw new InvalidOperationException("The Postman URL does not contain a host.");
        }

        var result = string.IsNullOrWhiteSpace(urlClass.Protocol) ? host : $"{urlClass.Protocol}://{host}";

        if (!string.IsNullOrWhiteSpace(urlClass.Port))
        {
            result += $":{urlClass.Port}";
        }

        var path = GetPath(urlClass.Path);

        if (!string.IsNullOrEmpty(path))
        {
            path = ResolvePathVariables(path, urlClass.Variable);

            if (!path.StartsWith('/'))
            {
                result += "/";
            }

            result += path;
        }

        var query = (urlClass.Query ?? [])
            .Where(x => x.Disabled != true)
            .Select(x =>
            {
                var key = EncodeQueryComponent(x.Key, context);
                return x.Value is null
                    ? key
                    : $"{key}={EncodeQueryComponent(x.Value, context)}";
            });

        var queryString = string.Join("&", query);

        if (!string.IsNullOrEmpty(queryString))
        {
            result += $"?{queryString}";
        }

        if (!string.IsNullOrEmpty(urlClass.Hash))
        {
            result += $"#{urlClass.Hash}";
        }

        return result;
    }

    private static string EncodeQueryComponent(string component, PostmanExecutionContext context)
    {
        var encoded = new StringBuilder();
        var literalStart = 0;

        void AppendLiteral(int end)
        {
            var start = literalStart;
            for (var i = start; i + 2 < end; i++)
            {
                if (component[i] != '%' || !char.IsAsciiHexDigit(component[i + 1]) || !char.IsAsciiHexDigit(component[i + 2]))
                {
                    continue;
                }

                encoded.Append(Uri.EscapeDataString(component.AsSpan(start, i - start)));
                encoded.Append(component, i, 3);
                i += 2;
                start = i + 1;
            }

            encoded.Append(Uri.EscapeDataString(component.AsSpan(start, end - start)));
        }

        foreach (Match match in VariableRegex().Matches(component))
        {
            AppendLiteral(match.Index);
            encoded.Append(Uri.EscapeDataString(ResolveVariables(match.Value, context)));
            literalStart = match.Index + match.Length;
        }

        AppendLiteral(component.Length);
        return encoded.ToString();
    }

    private static string GetHost(PostmanHost? host)
    {
        if (host is not { } value)
        {
            return string.Empty;
        }

        if (value.String is not null)
        {
            return value.String;
        }

        return value.StringArray is not null
            ? string.Join(".", value.StringArray)
            : string.Empty;
    }

    private static string GetPath(PostmanUrlPath? path)
    {
        if (path is not { } value)
        {
            return string.Empty;
        }

        if (value.String is not null)
        {
            return value.String;
        }

        return value.AnythingArray is not null
            ? string.Join("/", value.AnythingArray.Select(x =>
                x.String ?? x.PathClass?.Value ?? string.Empty))
            : string.Empty;
    }

    private static string ResolvePathVariables(
        string path,
        IEnumerable<PostmanVariable>? variables)
    {
        if (variables is null)
        {
            return path;
        }

        var values = variables
            .Where(x => x.Disabled != true && !string.IsNullOrEmpty(x.Key))
            .GroupBy(x => x.Key!, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.Last().Value?.ToString() ?? string.Empty);

        var segments = path.Split('/');

        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];

            if (segment.StartsWith(':') && values.TryGetValue(segment[1..], out var value))
            {
                segments[i] = value;
            }
        }

        return string.Join("/", segments);
    }

    private static string ResolveVariables(
        string input,
        PostmanExecutionContext context)
    {
        var resolving = new HashSet<string>(StringComparer.Ordinal);

        string Expand(string text) => VariableRegex().Replace(text, match =>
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

                    _ => Expand(context.GetVariable(key) ?? throw new InvalidOperationException($"Postman variable '{key}' is not defined."))
                };
            }
            finally
            {
                resolving.Remove(key);
            }
        });

        return Expand(input);
    }

    private static List<ScriptDefinition> ReadEvents(
        IEnumerable<PostmanEvent>? events,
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

    [GeneratedRegex(@"\{\{([^{}]+)\}\}")]
    private static partial Regex VariableRegex();

    private sealed record ScriptDefinition(string Source, string Listen, string Code);
}