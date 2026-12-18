using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PostmanRunner.Schema;

namespace PostmanRunner;

public sealed partial class PostmanExecutionContext
{
    public HttpRequestMessage CreateHttpRequest()
    {
        var request = Request;
        var method = request.Method ?? "GET";

        if (request.Url is not { } postmanUrl)
        {
            throw new InvalidOperationException("The Postman request does not contain a URL.");
        }

        var url = ResolveVariables(GetRawUrl(postmanUrl));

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
                httpRequest.Content = CreateHttpContent(body);
            }

            var explicitContentHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var header in GetHeaders(request.Header))
            {
                if (header.Disabled == true)
                {
                    continue;
                }

                var key = ResolveVariables(header.Key);
                var value = ResolveVariables(header.Value ?? string.Empty);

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

                if (explicitContentHeaders.Add(key))
                {
                    httpRequest.Content.Headers.Remove(key);
                }

                if (!httpRequest.Content.Headers.TryAddWithoutValidation(key, value))
                {
                    throw new InvalidOperationException($"Cannot apply header '{key}'.");
                }
            }

            ApplyAuthentication(httpRequest, request.Auth);

            return httpRequest;
        }
        catch
        {
            httpRequest.Dispose();
            throw;
        }
    }

    private void ApplyAuthentication(HttpRequestMessage httpRequest, PostmanAuth? auth)
    {
        if (auth is null)
        {
            return;
        }

        switch (auth.Type)
        {
            case PostmanAuthType.Noauth:
                break;

            case PostmanAuthType.Apikey:
                ApplyApiKeyAuthentication(httpRequest, auth);
                break;

            case PostmanAuthType.Basic:
                ApplyBasicAuthentication(httpRequest, auth);
                break;

            case PostmanAuthType.Bearer:
                ApplyBearerAuthentication(httpRequest, auth);
                break;

            default:
                throw new NotSupportedException($"Authentication type '{auth.Type}' is not supported.");
        }
    }

    private void ApplyApiKeyAuthentication(HttpRequestMessage httpRequest, PostmanAuth auth)
    {
        var parameters = (auth.Apikey ?? [])
            .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => GetStringValue(x.Last().Value), StringComparer.OrdinalIgnoreCase);

        var key = ResolveVariables(parameters.GetValueOrDefault("key") ?? string.Empty);
        var value = ResolveVariables(parameters.GetValueOrDefault("value") ?? string.Empty);
        var location = ResolveVariables(parameters.GetValueOrDefault("in") ?? "header");

        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidOperationException("The API key authentication name is missing.");
        }

        if (!parameters.ContainsKey("value"))
        {
            throw new InvalidOperationException("The API key authentication value is missing.");
        }

        switch (location.ToLowerInvariant())
        {
            case "header":
                httpRequest.Headers.Remove(key);

                if (!httpRequest.Headers.TryAddWithoutValidation(key, value))
                {
                    throw new InvalidOperationException($"Cannot apply API key authentication header '{key}'.");
                }

                break;

            case "query":
                AddApiKeyQueryParameter(httpRequest, key, value);
                break;

            default:
                throw new NotSupportedException($"API key authentication location '{location}' is not supported.");
        }
    }

    private static void AddApiKeyQueryParameter(HttpRequestMessage httpRequest, string key, string value)
    {
        var uri = httpRequest.RequestUri ?? throw new InvalidOperationException("The HTTP request does not contain a URI.");

        var builder = new UriBuilder(uri);

        var parameters = builder.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(parameter =>
            {
                var separator = parameter.IndexOf('=');
                var parameterKey = separator >= 0 ? parameter[..separator] : parameter;

                return !string.Equals(Uri.UnescapeDataString(parameterKey), key, StringComparison.Ordinal);
            })
            .ToList();

        parameters.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}");

        builder.Query = string.Join("&", parameters);

        httpRequest.RequestUri = builder.Uri;
    }

    private void ApplyBasicAuthentication(HttpRequestMessage httpRequest, PostmanAuth auth)
    {
        var parameters = (auth.Basic ?? [])
            .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => GetStringValue(x.Last().Value), StringComparer.OrdinalIgnoreCase);

        if (!parameters.TryGetValue("username", out var username) || username is null)
        {
            throw new InvalidOperationException("The Basic authentication username is missing.");
        }

        if (!parameters.TryGetValue("password", out var password) || password is null)
        {
            throw new InvalidOperationException("The Basic authentication password is missing.");
        }

        username = ResolveVariables(username);
        password = ResolveVariables(password);

        if (username.Contains(':'))
        {
            throw new InvalidOperationException("The Basic authentication username cannot contain a colon.");
        }

        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));

        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
    }

    private void ApplyBearerAuthentication(HttpRequestMessage httpRequest, PostmanAuth auth)
    {
        var parameters = (auth.Bearer ?? [])
            .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => GetStringValue(x.Last().Value), StringComparer.OrdinalIgnoreCase);

        var token = ResolveVariables(parameters.GetValueOrDefault("token") ?? string.Empty);

        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("The Bearer authentication token is missing.");
        }

        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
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

    private HttpContent? CreateHttpContent(PostmanBody body)
    {
        return body.Mode switch
        {
            PostmanMode.Raw => CreateRawContent(body),
            PostmanMode.Urlencoded => CreateUrlEncodedContent(body),
            PostmanMode.Formdata => CreateFormDataContent(body),
            PostmanMode.Graphql => CreateGraphqlContent(body),

            PostmanMode.File => throw new NotSupportedException("File request bodies are not supported."),

            null => null,

            _ => throw new NotSupportedException($"Body mode '{body.Mode}' is not supported.")
        };
    }

    private StringContent CreateRawContent(PostmanBody body)
    {
        var raw = ResolveVariables(body.Raw ?? string.Empty);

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

    private FormUrlEncodedContent CreateUrlEncodedContent(PostmanBody body)
    {
        var values = (body.Urlencoded ?? [])
            .Where(x => x.Disabled != true)
            .Select(x => new KeyValuePair<string, string>(
                ResolveVariables(x.Key),
                ResolveVariables(x.Value ?? string.Empty)));

        return new FormUrlEncodedContent(values);
    }

    private MultipartFormDataContent CreateFormDataContent(PostmanBody body)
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

                var key = ResolveVariables(field.Key);
                var value = ResolveVariables(field.Value ?? string.Empty);

                var fieldContent = new StringContent(value, Encoding.UTF8);

                try
                {
                    if (!string.IsNullOrWhiteSpace(field.ContentType))
                    {
                        fieldContent.Headers.ContentType = MediaTypeHeaderValue.Parse(
                            ResolveVariables(field.ContentType));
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

    private StringContent CreateGraphqlContent(PostmanBody body)
    {
        var graphql = body.Graphql
            ?? throw new InvalidOperationException("GraphQL request body is missing.");

        var query = graphql.TryGetValue("query", out var queryValue)
            ? ResolveVariables(queryValue?.ToString() ?? string.Empty)
            : string.Empty;

        JsonNode? variables = new JsonObject();

        if (graphql.TryGetValue("variables", out var variablesValue) && variablesValue is not null)
        {
            var variablesJson = variablesValue.ToString();

            if (!string.IsNullOrWhiteSpace(variablesJson))
            {
                variables = JsonNode.Parse(ResolveVariables(variablesJson));
            }
        }

        var payload = new JsonObject
        {
            ["query"] = query,
            ["variables"] = variables
        };

        return new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
    }

    private string GetRawUrl(PostmanUrl url)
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

        var protocol = urlClass.Protocol;
        if (string.IsNullOrWhiteSpace(protocol) && !string.IsNullOrWhiteSpace(urlClass.Raw))
        {
            host = ResolveVariables(host);
            if (!host.Contains("://", StringComparison.Ordinal))
            {
                protocol = GetRawProtocol(urlClass.Raw);
            }
        }

        var result = string.IsNullOrWhiteSpace(protocol) ? host : $"{protocol}://{host}";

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
                var key = EncodeQueryComponent(x.Key);
                return x.Value is null
                    ? key
                    : $"{key}={EncodeQueryComponent(x.Value)}";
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

    private string? GetRawProtocol(string raw)
    {
        var separator = raw.IndexOf("://", StringComparison.Ordinal);
        if (separator > 0)
        {
            var prefix = raw[..separator];
            if (!prefix.Contains('/') && !prefix.Contains('?') && !prefix.Contains('#'))
            {
                var protocol = ResolveVariables(prefix);
                return Uri.CheckSchemeName(protocol) ? protocol : null;
            }
        }

        var match = Constants.VariableRegex().Match(raw);
        if (match.Success && match.Index == 0)
        {
            var value = ResolveVariables(match.Value);
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                value.Contains("://", StringComparison.Ordinal))
            {
                return uri.Scheme;
            }
        }

        return null;
    }

    private string EncodeQueryComponent(string component)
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

        foreach (Match match in Constants.VariableRegex().Matches(component))
        {
            AppendLiteral(match.Index);
            encoded.Append(Uri.EscapeDataString(ResolveVariables(match.Value)));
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
}
