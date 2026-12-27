using PostmanRunner.Models;
using PostmanRunner.Schema;

namespace PostmanRunner;

public interface IPostmanCollectionRunner
{
    Task<PostmanCollectionResult> RunAsync(PostmanCollection collection, PostmanEnvironment? environment, string? folderName = null, PostmanRunSettings? settings = null, IProgress<PostmanRunnerProgress>? progress = null, CancellationToken cancellationToken = default);

    Task<PostmanCollectionResult> RunAsync(string collectionPath, string environmentPath, string? folderName = null, PostmanRunSettings? settings = null, IProgress<PostmanRunnerProgress>? progress = null, CancellationToken cancellationToken = default);

    Task<PostmanCollectionResult> RunJsonAsync(string collectionJson, string? environmentJson, string? folderName = null, PostmanRunSettings? settings = null, IProgress<PostmanRunnerProgress>? progress = null, CancellationToken cancellationToken = default);
}