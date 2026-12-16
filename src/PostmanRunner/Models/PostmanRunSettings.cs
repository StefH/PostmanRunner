namespace PostmanRunner.Models;

public sealed class PostmanRunSettings
{
    public TimeSpan DelayBetweenRequests { get; init; } = TimeSpan.FromMilliseconds(500);
}