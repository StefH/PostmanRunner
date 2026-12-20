using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PostmanRunner;
using PostmanRunner.Extensions;
using PostmanRunner.Schema;

var collectionPath = "Stef-Test.postman_collection.json";
var environmentPath = "ENV.postman_environment.json";

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();

builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "HH:mm:ss.fff ";
    options.IncludeScopes = false;
});

builder.Services.AddPostmanRunner();

using var host = builder.Build();

var logger = host.Services.GetRequiredService<ILogger<Program>>();
var runner = host.Services.GetRequiredService<IPostmanCollectionRunner>();
var configuration = host.Services.GetRequiredService<IConfiguration>();
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();

await host.StartAsync();

var collection = PostmanCollection.FromJson(await File.ReadAllTextAsync(collectionPath))!;
var environment = PostmanCollection.EnvironmentFromJson(await File.ReadAllTextAsync(environmentPath))!;

try
{
    foreach (var folderName in new[] { "PostmanEcho", "Google" })
    {
        try
        {
            var result = await runner.RunAsync(collection, environment, folderName, cancellationToken: lifetime.ApplicationStopping);
            if (!@result.Success)
            {
                logger.LogError("Folder {Name} failed", folderName);
            }
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            logger.LogWarning("Postman execution cancelled.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Postman execution failed.");
        }
    }

    return 0;
}
finally
{
    await host.StopAsync();
}