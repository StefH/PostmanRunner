namespace PostmanRunner.Models;

/// <summary>
/// Provides progress information for a Postman request.
/// </summary>
/// <param name="Index">The 1-based index of the current request.</param>
/// <param name="MaxRequests">The total number of requests.</param>
/// <param name="Path">The path of the Postman collection item.</param>
/// <param name="HttpVerb">The HTTP method used by the request.</param>
/// <param name="Url">The URL of the request.</param>
public sealed record PostmanRunnerProgress(int Index, int MaxRequests, string Path, string HttpVerb, string Url);