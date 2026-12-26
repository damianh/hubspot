using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Events;

public sealed record DomainEvent(
    string EventId,
    string EventType,
    string CorrelationId,
    string? CausationId,
    int Depth,
    DateTimeOffset OccurredAt,
    ChangeAttribution Attribution,
    string? ObjectTypeId = null,
    string? RecordId = null,
    Dictionary<string, string?>? Data = null);

public interface IDomainEventSubscriber
{
    int Order => 100;
    void OnEvent(DomainEvent domainEvent, EventDispatchContext context);
}

public sealed class EventDispatchContext
{
    private readonly HashSet<string> _visitedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _activeRules = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _ruleExecutionCounts = new(StringComparer.OrdinalIgnoreCase);

    public EventDispatchContext(string correlationId, int maxDepth)
    {
        CorrelationId = correlationId;
        MaxDepth = maxDepth;
    }

    public string CorrelationId { get; }
    public int MaxDepth { get; }

    public bool TryMarkRuleExecution(string objectTypeId, string recordId, string propertyOrRuleKey) =>
        _visitedKeys.Add($"{objectTypeId}:{recordId}:{propertyOrRuleKey}");

    public bool TryEnterRuleExecution(string objectTypeId, string recordId, string propertyOrRuleKey, int maxExecutions = 8)
    {
        var key = $"{objectTypeId}:{recordId}:{propertyOrRuleKey}";
        if (_activeRules.Contains(key))
        {
            return false;
        }

        _ruleExecutionCounts.TryGetValue(key, out var count);
        if (count >= maxExecutions)
        {
            return false;
        }

        _activeRules.Add(key);
        _ruleExecutionCounts[key] = count + 1;
        return true;
    }

    public void ExitRuleExecution(string objectTypeId, string recordId, string propertyOrRuleKey) =>
        _activeRules.Remove($"{objectTypeId}:{recordId}:{propertyOrRuleKey}");
}

public sealed class DomainEventBus : ISnapshotParticipant
{
    private const int MaxRetainedEvents = 1000;

    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly HubSpotSimulatorOptions _options;
    private readonly List<IDomainEventSubscriber> _subscribers = [];
    private readonly LinkedList<DomainEvent> _recentEvents = new();
    private readonly ConcurrentDictionary<Guid, Channel<DomainEvent>> _liveSubscribers = new();
    private readonly AsyncLocal<EventDispatchContext?> _activeContext = new();

    public DomainEventBus(TimeProvider timeProvider, HubSpotSimulatorOptions options)
    {
        _timeProvider = timeProvider;
        _options = options;
    }

    public string SnapshotKey => "eventLog";

    public void RegisterSubscriber(IDomainEventSubscriber subscriber)
    {
        lock (_lock)
        {
            _subscribers.Add(subscriber);
            _subscribers.Sort((a, b) => a.Order.CompareTo(b.Order));
        }
    }

    public DomainEvent Publish(
        string eventType,
        ChangeAttribution attribution,
        string? objectTypeId = null,
        string? recordId = null,
        Dictionary<string, string?>? data = null,
        string? correlationId = null,
        string? causationId = null,
        int depth = 0)
    {
        var active = _activeContext.Value;
        var effectiveCorrelationId = correlationId ?? active?.CorrelationId ?? Guid.NewGuid().ToString("N");
        var effectiveDepth = depth;

        var domainEvent = new DomainEvent(
            Guid.NewGuid().ToString("N"),
            eventType,
            effectiveCorrelationId,
            causationId,
            effectiveDepth,
            _timeProvider.GetUtcNow(),
            attribution,
            objectTypeId,
            recordId,
            data);

        lock (_lock)
        {
            _recentEvents.AddFirst(domainEvent);
            while (_recentEvents.Count > MaxRetainedEvents)
            {
                _recentEvents.RemoveLast();
            }
        }

        // Broadcast to SSE / live UI subscribers
        foreach (var (_, channel) in _liveSubscribers)
        {
            channel.Writer.TryWrite(domainEvent);
        }

        if (effectiveDepth >= _options.MaxCausationDepth)
        {
            return domainEvent;
        }

        var isRoot = active is null;
        var dispatchContext = active ?? new EventDispatchContext(effectiveCorrelationId, _options.MaxCausationDepth);
        if (isRoot)
        {
            _activeContext.Value = dispatchContext;
        }

        try
        {
            IDomainEventSubscriber[] snapshot;
            lock (_lock)
            {
                snapshot = [.. _subscribers];
            }

            foreach (var subscriber in snapshot)
            {
                subscriber.OnEvent(domainEvent, dispatchContext);
            }
        }
        finally
        {
            if (isRoot)
            {
                _activeContext.Value = null;
            }
        }

        return domainEvent;
    }

    public IReadOnlyList<DomainEvent> GetRecentEvents(int limit = 100, string? correlationId = null)
    {
        lock (_lock)
        {
            IEnumerable<DomainEvent> query = _recentEvents;
            if (!string.IsNullOrWhiteSpace(correlationId))
            {
                query = query.Where(e => string.Equals(e.CorrelationId, correlationId, StringComparison.OrdinalIgnoreCase));
            }

            return query.Take(Math.Clamp(limit, 1, MaxRetainedEvents)).ToList();
        }
    }

    public (Guid SubscriptionId, ChannelReader<DomainEvent> Reader) SubscribeLive()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<DomainEvent>(new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _liveSubscribers[id] = channel;
        return (id, channel.Reader);
    }

    public void UnsubscribeLive(Guid subscriptionId)
    {
        if (_liveSubscribers.TryRemove(subscriptionId, out var channel))
        {
            channel.Writer.TryComplete();
        }
    }

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            return JsonSerializer.SerializeToElement(_recentEvents.ToList());
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        var events = JsonSerializer.Deserialize<List<DomainEvent>>(state.GetRawText());
        if (events is null) return;

        lock (_lock)
        {
            _recentEvents.Clear();
            foreach (var ev in events.Take(MaxRetainedEvents))
            {
                _recentEvents.AddLast(ev);
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _recentEvents.Clear();
        }
    }
}
