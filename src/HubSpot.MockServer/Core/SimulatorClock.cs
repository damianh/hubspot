namespace DamianH.HubSpot.MockServer.Core;

public sealed class SimulatorClock : TimeProvider
{
    private readonly TimeProvider _baseProvider;
    private readonly Lock _lock = new();
    private bool _frozen;
    private DateTimeOffset _frozenAt;
    private TimeSpan _offset = TimeSpan.Zero;

    public SimulatorClock(TimeProvider? baseProvider = null) =>
        _baseProvider = baseProvider ?? System;

    public event Action<DateTimeOffset>? ClockAdvanced;
    public event Action? ClockUnfrozen;

    public bool IsFrozen
    {
        get
        {
            lock (_lock)
            {
                return _frozen;
            }
        }
    }

    public TimeSpan Offset
    {
        get
        {
            lock (_lock)
            {
                return _offset;
            }
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_lock)
        {
            if (_frozen)
            {
                return _frozenAt;
            }

            return _baseProvider.GetUtcNow() + _offset;
        }
    }

    public DateTimeOffset Freeze(DateTimeOffset? at = null)
    {
        DateTimeOffset now;
        bool timeChanged;
        lock (_lock)
        {
            var previous = _frozen ? _frozenAt : _baseProvider.GetUtcNow() + _offset;
            now = at ?? previous;
            timeChanged = at.HasValue && now != previous;
            _frozen = true;
            _frozenAt = now;
        }

        if (timeChanged)
        {
            ClockAdvanced?.Invoke(now);
        }

        return now;
    }

    public DateTimeOffset Unfreeze()
    {
        DateTimeOffset now;
        bool wasFrozen;
        lock (_lock)
        {
            wasFrozen = _frozen;
            if (_frozen)
            {
                _offset = _frozenAt - _baseProvider.GetUtcNow();
                _frozen = false;
            }

            now = _baseProvider.GetUtcNow() + _offset;
        }

        if (wasFrozen)
        {
            ClockUnfrozen?.Invoke();
        }

        return now;
    }

    public DateTimeOffset SetUtcNow(DateTimeOffset utcNow)
    {
        lock (_lock)
        {
            if (_frozen)
            {
                _frozenAt = utcNow;
            }
            else
            {
                _offset = utcNow - _baseProvider.GetUtcNow();
            }
        }

        ClockAdvanced?.Invoke(utcNow);
        return utcNow;
    }

    public DateTimeOffset Advance(TimeSpan delta)
    {
        DateTimeOffset now;
        lock (_lock)
        {
            if (_frozen)
            {
                _frozenAt += delta;
                now = _frozenAt;
            }
            else
            {
                _offset += delta;
                now = _baseProvider.GetUtcNow() + _offset;
            }
        }

        ClockAdvanced?.Invoke(now);
        return now;
    }

    internal void Restore(DateTimeOffset utcNow, bool frozen)
    {
        lock (_lock)
        {
            if (frozen)
            {
                _frozen = true;
                _frozenAt = utcNow;
                _offset = TimeSpan.Zero;
            }
            else
            {
                _frozen = false;
                _frozenAt = default;
                _offset = utcNow - _baseProvider.GetUtcNow();
            }
        }

        if (!frozen)
        {
            ClockUnfrozen?.Invoke();
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _frozen = false;
            _frozenAt = default;
            _offset = TimeSpan.Zero;
        }

        ClockUnfrozen?.Invoke();
    }
}
