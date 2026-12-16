using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PostmanRunner;
using PostmanRunner.ConsoleApp;
using PostmanRunner.Extensions;
using PostmanRunner.Schema;

SandboxTests.Test();

var collectionPath = "GoogleTest.postman_collection.json";
var environmentPath = "GOOGLE.postman_environment.json";
var apiName = "Google";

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

try
{
    var collection = PostmanCollection.FromJson(await File.ReadAllTextAsync(collectionPath))!;

    var environment = PostmanCollection.EnvironmentFromJson(await File.ReadAllTextAsync(environmentPath))!;

    var result = await runner.RunAsync(collection, environment, apiName, null, lifetime.ApplicationStopping);

    logger.LogInformation("Success: {Success}", result.Success);
    logger.LogInformation("Requests: {Requests}", result.TotalRequests);
    logger.LogInformation("Passed assertions: {SuccessfulAssertions}", result.SuccessfulAssertions);
    logger.LogInformation("Failed assertions: {result.Success}", result.FailedAssertions);

    return result.Success ? 0 : 1;
}
catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
{
    logger.LogWarning("Postman execution cancelled.");

    return 130;
}
catch (Exception ex)
{
    logger.LogError(ex, "Postman execution failed.");

    return 1;
}
finally
{
    await host.StopAsync();
}
