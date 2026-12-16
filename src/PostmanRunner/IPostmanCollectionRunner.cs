using PostmanRunner.Models;
using PostmanRunner.Schema;

namespace PostmanRunner
{
    public interface IPostmanCollectionRunner
    {
        Task<PostmanCollectionResult> RunAsync(PostmanCollection collection, PostmanEnvironment? environment, string apiName, PostmanRunSettings? settings = null, CancellationToken cancellationToken = default);
        Task<PostmanCollectionResult> RunAsync(string collectionPath, string environmentPath, string apiName, PostmanRunSettings? settings = null, CancellationToken cancellationToken = default);
        Task<PostmanCollectionResult> RunJsonAsync(string collectionJson, string? environmentJson, string apiName, PostmanRunSettings? settings = null, CancellationToken cancellationToken = default);
    }
}