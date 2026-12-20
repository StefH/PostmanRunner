namespace PostmanRunner.Models;

public sealed class PostmanRunSettings
{
    /// <summary>
    /// Gets the maximum number of nested variable references that can be resolved.
    /// </summary>
    public const int MaxDepth = 64;

    /// <summary>
    /// Gets the delay between requests. The delay is applied after each request, including the final request.
    /// </summary>
    public TimeSpan DelayBetweenRequests { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Gets the maximum time to wait for Postman sandbox initialization and script events.
    /// </summary>
    public TimeSpan WaitForEventTimeout { get; init; } = TimeSpan.FromSeconds(10);
}