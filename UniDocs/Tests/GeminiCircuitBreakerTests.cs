using System.Net;
using UniDocs.Services;
using Xunit;

namespace UniDocs.Tests;

public sealed class GeminiCircuitBreakerTests
{
    [Fact]
    public async Task QuotaUsesRetryAfterAndAllowsOnlyOneRecoveryProbe()
    {
        var clock = new TestClock();
        var probe = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var throttled = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        throttled.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(12));
        using var handler = new Fixture(attempt => attempt switch
        {
            1 => Task.FromResult(throttled),
            2 => probe.Task,
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))
        });
        using var client = new HttpClient(handler);
        var breaker = new GeminiCircuitBreaker(clock);
        var first = await Assert.ThrowsAsync<GeminiPausedException>(() => Send(breaker, client));
        Assert.Equal(429, first.Status);
        Assert.Equal(12, first.RetryAfterSeconds);

        clock.Advance(11);
        Assert.Equal(1, (await Assert.ThrowsAsync<GeminiPausedException>(() => Send(breaker, client))).RetryAfterSeconds);
        Assert.Equal(1, handler.Attempts);
        clock.Advance(1);
        var recovery = Send(breaker, client);
        await Assert.ThrowsAsync<GeminiPausedException>(() => Send(breaker, client));
        Assert.Equal(2, handler.Attempts);
        probe.SetResult(new HttpResponseMessage(HttpStatusCode.OK));
        using var recovered = await recovery;
        using var next = await Send(breaker, client);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal(3, handler.Attempts);
    }

    [Fact]
    public async Task ThreeTransientFailuresTripTheCircuitAndARejectedProbeReopensIt()
    {
        var clock = new TestClock();
        var breaker = new GeminiCircuitBreaker(clock);
        using var handler = new Fixture(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var client = new HttpClient(handler);
        using var first = await Send(breaker, client);
        using var second = await Send(breaker, client);
        Assert.Equal(503, (await Assert.ThrowsAsync<GeminiPausedException>(() => Send(breaker, client))).Status);
        await Assert.ThrowsAsync<GeminiPausedException>(() => Send(breaker, client));
        Assert.Equal(3, handler.Attempts);
        clock.Advance(30);
        var failedProbe = await Assert.ThrowsAsync<GeminiPausedException>(() => Send(breaker, client));
        Assert.Equal(30, failedProbe.RetryAfterSeconds);
        Assert.Equal(4, handler.Attempts);
    }

    private static async Task<HttpResponseMessage> Send(GeminiCircuitBreaker breaker, HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.invalid");
        return await breaker.SendAsync(client, request, default, default);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int seconds) => now = now.AddSeconds(seconds);
    }

    private sealed class Fixture(Func<int, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Attempts { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(++Attempts);
    }
}
