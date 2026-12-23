using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Platform.Integrations;

internal sealed class ApiKeyRateLimiter
{
    private readonly ConcurrentDictionary<Guid, Window> _windows = new();
    private readonly int _permitLimit;

    public ApiKeyRateLimiter(IConfiguration configuration)
    {
        _permitLimit = Math.Max(1, configuration.GetValue<int?>("RateLimit:ApiKeyPermitLimitPerMinute") ?? 120);
    }

    internal ApiKeyRateLimitDecision Acquire(Guid apiKeyId, DateTimeOffset now)
    {
        var minute = now.ToUnixTimeSeconds() / 60;
        var window = _windows.GetOrAdd(apiKeyId, _ => new Window());

        lock (window)
        {
            if (window.Minute != minute)
            {
                window.Minute = minute;
                window.Count = 0;
            }

            if (window.Count >= _permitLimit)
            {
                var secondsUntilNextMinute = 60 - (now.ToUnixTimeSeconds() % 60);
                return new ApiKeyRateLimitDecision(false, TimeSpan.FromSeconds(secondsUntilNextMinute));
            }

            window.Count++;
            return new ApiKeyRateLimitDecision(true, TimeSpan.Zero);
        }
    }

    private sealed class Window
    {
        internal long Minute { get; set; } = -1;
        internal int Count { get; set; }
    }
}

internal readonly record struct ApiKeyRateLimitDecision(bool Allowed, TimeSpan RetryAfter);
