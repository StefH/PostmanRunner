using Microsoft.Extensions.DependencyInjection;

namespace PostmanRunner.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddPostmanRunner(this IServiceCollection services, bool redactLoggedHeaders = true)
    {
        services.AddHttpClient(PostmanCollectionRunner.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(60);
        })
        .RedactLoggedHeaders(_ => redactLoggedHeaders)
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            UseCookies = false
        });

        services.AddTransient<IPostmanCollectionRunner, PostmanCollectionRunner>();

        return services;
    }
}