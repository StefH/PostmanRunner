using System.Net;

namespace PostmanRunner.Tests;

public partial class SandboxTests
{
    [Fact]
    public async Task Dispose_IsIdempotentAndRejectsFurtherOperationsWithoutDisposingClient()
    {
        // Arrange
        using var client = new HttpClient(new ImmediateHandler());
        var sandbox = new PostmanSandbox(client);

        // Act
        sandbox.Dispose();
        sandbox.Dispose();

        // Assert
        Assert.Throws<ObjectDisposedException>(() => sandbox.Execute("1"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => sandbox.ExecuteScriptAsync("1"));
        using var response = await client.GetAsync("https://example.test/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Dispose_WaitsForActiveExecutionAndRejectsQueuedAndNewWork()
    {
        // Arrange
        using var handler = new PendingHandler();
        using var client = new HttpClient(handler);
        var sandbox = new PostmanSandbox(client, TimeSpan.FromSeconds(15));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var active = sandbox.ExecuteScriptAsync("""
            pm.sendRequest('https://example.test/', (err, response) => {
                pm.test('completed', () => pm.expect(response.code).to.equal(200));
            });
            """, cancellationToken: timeout.Token);
        await handler.Started.Task.WaitAsync(timeout.Token);
        var queued = sandbox.ExecuteScriptAsync("throw new Error('must not run');", cancellationToken: timeout.Token);

        try
        {
            // Act
            var dispose = Task.Run(sandbox.Dispose);
            while (true)
            {
                try
                {
                    await sandbox.ExecuteScriptAsync("1", cancellationToken: cancelled.Token);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (OperationCanceledException) when (!timeout.IsCancellationRequested)
                {
                    await Task.Delay(10, timeout.Token);
                }
            }

            // Assert
            Assert.False(dispose.IsCompleted);
            Assert.False(active.IsCompleted);
            Assert.Throws<ObjectDisposedException>(() => sandbox.Execute("1"));

            // Act
            var secondDisposeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondDispose = Task.Run(() =>
            {
                secondDisposeStarted.SetResult();
                sandbox.Dispose();
            });
            await secondDisposeStarted.Task.WaitAsync(timeout.Token);

            // Assert
            Assert.False(secondDispose.IsCompleted);

            // Act
            handler.Release.TrySetResult();
            var result = await active.WaitAsync(timeout.Token);
            await Task.WhenAll(dispose, secondDispose).WaitAsync(timeout.Token);

            // Assert
            Assert.True(result.Success, result.Error);
            Assert.True(Assert.Single(result.Assertions).Success);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => queued.WaitAsync(timeout.Token));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => sandbox.ExecuteScriptAsync("1"));
        }
        finally
        {
            handler.Release.TrySetResult();
        }
    }

    private sealed class ImmediateHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }
}
