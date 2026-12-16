using PostmanRunner.Schema;

namespace PostmanRunner.Models;

public sealed class PostmanCollectionResult
{
    public required string Name { get; init; }

    public TimeSpan Duration { get; set; }

    public List<PostmanRequestResult> Requests { get; } = [];

    public List<PostmanVariable> Environment { get; set; } = [];

    public List<PostmanVariable> CollectionVariables { get; set; } = [];

    public int TotalRequests => Requests.Count;

    public int SuccessfulRequests => Requests.Count(x => x.Success);

    public int FailedRequests => Requests.Count(x => !x.Success);

    public int TotalAssertions => Requests.Sum(x => x.Assertions.Count());

    public int SuccessfulAssertions =>
        Requests.Sum(x => x.Assertions.Count(a => a.Success && !a.Skipped));

    public int FailedAssertions =>
        Requests.Sum(x => x.Assertions.Count(a => !a.Success && !a.Skipped));

    public int SkippedAssertions =>
        Requests.Sum(x => x.Assertions.Count(a => a.Skipped));

    public bool Success => Requests.All(x => x.Success);
}