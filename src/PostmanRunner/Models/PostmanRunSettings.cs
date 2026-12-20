namespace PostmanRunner.Models;

public sealed class PostmanRunSettings
{
    public const int MaxDepth = 64;

    public TimeSpan DelayBetweenRequests { get; init; } = TimeSpan.FromMilliseconds(200);

    public TimeSpan WaitForEventTimeout { get; init; } = TimeSpan.FromSeconds(10);
}