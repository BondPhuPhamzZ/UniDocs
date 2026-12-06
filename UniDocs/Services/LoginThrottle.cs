using Microsoft.Extensions.Caching.Memory;

namespace UniDocs.Services;

/// <summary>
/// Pauses password attempts for one account from one address after repeated failures.
/// The address is part of the key so that a stranger cannot lock the owner out.
/// </summary>
public sealed class LoginThrottle(TimeProvider clock) : IDisposable
{
    public const int MaxFailures = 8;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 50_000 });
    private readonly object sync = new();

    public bool IsPaused(string email, string address)
    {
        lock (sync)
            return cache.TryGetValue(Key(email, address), out Attempts? attempts) &&
                attempts!.Until > clock.GetUtcNow() && attempts.Failures >= MaxFailures;
    }

    public void RecordFailure(string email, string address)
    {
        lock (sync)
        {
            var now = clock.GetUtcNow();
            int failures = cache.TryGetValue(Key(email, address), out Attempts? attempts) && attempts!.Until > now
                ? attempts.Failures + 1 : 1;
            cache.Set(Key(email, address), new Attempts(failures, now + Window),
                new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(Window));
        }
    }

    public void Clear(string email, string address) => cache.Remove(Key(email, address));

    public void Dispose() => cache.Dispose();

    private static (string, string) Key(string email, string address) => (email.Trim().ToUpperInvariant(), address);

    private sealed record Attempts(int Failures, DateTimeOffset Until);
}
