namespace PostmanRunner.Tests;

internal sealed class TestHttpClientFactory : IHttpClientFactory, IDisposable
{
    private readonly SocketsHttpHandler _handler = new() { UseCookies = false };

    public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false)
    {
        Timeout = TimeSpan.FromSeconds(60)
    };

    public void Dispose() => _handler.Dispose();
}
