using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Policies;

public sealed record RateLimitConfig(
    bool Enabled,
    int BurstLimit,
    int BurstWindowMs,
    int DailyLimit);

public sealed record RateLimitDecision(
    bool Allowed,
    string? PolicyName,
    int BurstMax,
    int BurstRemaining,
    int BurstIntervalMs,
    int DailyMax,
    int DailyRemaining,
    int RetryAfterSeconds);

public sealed class TokenBucketRateLimiter
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;

    private bool _enabled;
    private int _burstLimit;
    private int _burstWindowMs;
    private int _dailyLimit;

    private double _burstTokens;
    private DateTimeOffset _lastBurstRefill;
    private int _dailyRemaining;
    private DateOnly _currentDay;

    public TokenBucketRateLimiter(TimeProvider timeProvider, HubSpotSimulatorOptions options)
    {
        _timeProvider = timeProvider;
        _enabled = options.EnableRateLimiting;
        _burstLimit = Math.Max(1, options.RateLimitBurstMax);
        _burstWindowMs = Math.Max(100, options.RateLimitBurstIntervalMs);
        _dailyLimit = Math.Max(1, options.RateLimitDailyMax);

        var now = _timeProvider.GetUtcNow();
        _burstTokens = _burstLimit;
        _lastBurstRefill = now;
        _dailyRemaining = _dailyLimit;
        _currentDay = DateOnly.FromDateTime(now.UtcDateTime);
    }

    public RateLimitConfig GetConfig()
    {
        lock (_lock)
        {
            return new RateLimitConfig(_enabled, _burstLimit, _burstWindowMs, _dailyLimit);
        }
    }

    public RateLimitConfig Configure(bool? enabled = null, int? burstLimit = null, int? burstWindowMs = null, int? dailyLimit = null)
    {
        lock (_lock)
        {
            if (enabled.HasValue) _enabled = enabled.Value;
            if (burstLimit.HasValue) _burstLimit = Math.Max(1, burstLimit.Value);
            if (burstWindowMs.HasValue) _burstWindowMs = Math.Max(100, burstWindowMs.Value);
            if (dailyLimit.HasValue) _dailyLimit = Math.Max(1, dailyLimit.Value);

            _burstTokens = Math.Min(_burstTokens, _burstLimit);
            _dailyRemaining = Math.Min(_dailyRemaining, _dailyLimit);
            return new RateLimitConfig(_enabled, _burstLimit, _burstWindowMs, _dailyLimit);
        }
    }

    public void ResetBuckets()
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();
            _burstTokens = _burstLimit;
            _lastBurstRefill = now;
            _dailyRemaining = _dailyLimit;
            _currentDay = DateOnly.FromDateTime(now.UtcDateTime);
        }
    }

    public RateLimitDecision TryAcquire()
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();
            RefillLocked(now);

            if (!_enabled)
            {
                return new RateLimitDecision(
                    true,
                    null,
                    _burstLimit,
                    (int)Math.Floor(_burstTokens),
                    _burstWindowMs,
                    _dailyLimit,
                    _dailyRemaining,
                    0);
            }

            if (_dailyRemaining <= 0)
            {
                var nextMidnight = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
                var retrySecs = Math.Max(1, (int)Math.Ceiling((nextMidnight - now).TotalSeconds));
                return new RateLimitDecision(
                    false,
                    "DAILY",
                    _burstLimit,
                    (int)Math.Floor(_burstTokens),
                    _burstWindowMs,
                    _dailyLimit,
                    0,
                    retrySecs);
            }

            if (_burstTokens < 1.0)
            {
                var msPerToken = (double)_burstWindowMs / _burstLimit;
                var missing = 1.0 - _burstTokens;
                var retrySecs = Math.Max(1, (int)Math.Ceiling(missing * msPerToken / 1000.0));
                return new RateLimitDecision(
                    false,
                    "SECONDLY",
                    _burstLimit,
                    0,
                    _burstWindowMs,
                    _dailyLimit,
                    _dailyRemaining,
                    retrySecs);
            }

            _burstTokens -= 1.0;
            _dailyRemaining -= 1;

            return new RateLimitDecision(
                true,
                null,
                _burstLimit,
                (int)Math.Floor(_burstTokens),
                _burstWindowMs,
                _dailyLimit,
                _dailyRemaining,
                0);
        }
    }

    private void RefillLocked(DateTimeOffset now)
    {
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        if (day != _currentDay)
        {
            _currentDay = day;
            _dailyRemaining = _dailyLimit;
        }

        if (now > _lastBurstRefill)
        {
            var elapsedMs = (now - _lastBurstRefill).TotalMilliseconds;
            var tokensToAdd = elapsedMs * _burstLimit / _burstWindowMs;
            _burstTokens = Math.Min(_burstLimit, _burstTokens + tokensToAdd);
            _lastBurstRefill = now;
        }
        else if (now < _lastBurstRefill)
        {
            // Clock rewound via SimulatorClock.Set
            _lastBurstRefill = now;
        }
    }
}
