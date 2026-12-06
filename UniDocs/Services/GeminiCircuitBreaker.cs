using System.Net;
using System.Net.Http.Headers;

namespace UniDocs.Services;

internal sealed class GeminiCircuitBreaker(TimeProvider clock)
{
    private static readonly TimeSpan FailureCooldown = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan QuotaCooldown = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(1);
    private readonly object sync = new();
    private DateTimeOffset retryAt;
    private DateTimeOffset lastFailure;
    private int failures;
    private long generation;
    private bool probeRunning;
    private int openStatus;

    public GeminiPausedException? GetPause()
    {
        lock (sync)
        {
            var now = clock.GetUtcNow();
            return retryAt > now || probeRunning ? Pause(now) : null;
        }
    }

    public async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request,
        CancellationToken operationToken, CancellationToken callerToken)
    {
        operationToken.ThrowIfCancellationRequested();
        long attempt;
        bool probe;
        lock (sync)
        {
            var now = clock.GetUtcNow();
            if (retryAt > now || probeRunning) throw Pause(now);
            attempt = generation;
            probe = retryAt != default;
            if (probe) probeRunning = true;
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, operationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            var failurePause = Complete(attempt, probe, null, null, callerToken.IsCancellationRequested);
            if (failurePause is not null) throw failurePause;
            throw;
        }
        catch
        {
            Complete(attempt, probe, null, null, abandoned: true);
            throw;
        }

        var pause = Complete(attempt, probe, response.StatusCode, response.Headers.RetryAfter, abandoned: false);
        if (pause is null) return response;
        response.Dispose();
        throw pause;
    }

    private GeminiPausedException? Complete(long attempt, bool wasProbe, HttpStatusCode? status,
        RetryConditionHeaderValue? retryAfter, bool abandoned)
    {
        lock (sync)
        {
            var now = clock.GetUtcNow();
            if (status == HttpStatusCode.TooManyRequests)
            {
                var delay = SuggestedDelay(retryAfter, now) ?? QuotaCooldown;
                Open(now + delay, 429);
                return Pause(now);
            }
            if (attempt != generation) return null;
            if (wasProbe) probeRunning = false;
            if (abandoned) return null;

            bool transient = status is null or HttpStatusCode.RequestTimeout || (int?)status >= 500;
            if (!transient)
            {
                failures = 0;
                retryAt = default;
                return null;
            }

            failures = now - lastFailure <= FailureWindow ? failures + 1 : 1;
            lastFailure = now;
            var suggested = SuggestedDelay(retryAfter, now);
            if (!wasProbe && failures < 3 && suggested is null) return null;
            Open(now + (suggested ?? FailureCooldown), 503);
            return Pause(now);
        }
    }

    private void Open(DateTimeOffset until, int status)
    {
        if (until > retryAt || status == 429 && openStatus != 429)
        {
            if (until > retryAt) retryAt = until;
            openStatus = status;
        }
        probeRunning = false;
        generation++;
        failures = 0;
    }

    private GeminiPausedException Pause(DateTimeOffset now) =>
        new(openStatus, (int)Math.Clamp(Math.Ceiling((retryAt - now).TotalSeconds), 1, int.MaxValue));

    private static TimeSpan? SuggestedDelay(RetryConditionHeaderValue? header, DateTimeOffset now)
    {
        var delay = header?.Delta ?? header?.Date - now;
        return delay > TimeSpan.Zero ? delay : null;
    }
}

internal sealed class GeminiPausedException(int status, int retryAfterSeconds) : Exception
{
    public int Status { get; } = status;
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}
