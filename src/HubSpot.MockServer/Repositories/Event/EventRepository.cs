namespace DamianH.HubSpot.MockServer.Repositories.Event;

internal class EventRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, CustomEvent> _events = new();
    private readonly Dictionary<string, EventDefinition> _definitions = new();
    private long _nextEventId = 1;
    private long _nextDefinitionId = 1;

    public EventRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public void SendEvent(CustomEvent customEvent)
    {
        lock (_lock)
        {
            customEvent.Id = (_nextEventId++).ToString();
            customEvent.OccurredAt = customEvent.OccurredAt == default
                ? _timeProvider.GetUtcNow().UtcDateTime
                : customEvent.OccurredAt;
            _events[customEvent.Id] = customEvent;
        }
    }

    public IEnumerable<CustomEvent> GetEvents(string? eventName = null, DateTime? after = null)
    {
        lock (_lock)
        {
            var events = _events.Values.AsEnumerable();

            if (eventName != null)
            {
                events = events.Where(e => e.EventName == eventName);
            }

            if (after.HasValue)
            {
                events = events.Where(e => e.OccurredAt >= after.Value);
            }

            return events.OrderByDescending(e => e.OccurredAt).ToList();
        }
    }

    public List<CustomEvent> GetAllEvents()
    {
        lock (_lock)
        {
            return _events.Values.OrderByDescending(e => e.OccurredAt).ToList();
        }
    }

    public EventDefinition CreateDefinition(EventDefinition definition)
    {
        lock (_lock)
        {
            definition.Id = (_nextDefinitionId++).ToString();
            definition.CreatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            _definitions[definition.Id] = definition;
            return definition;
        }
    }

    public EventDefinition? GetDefinition(string definitionId)
    {
        lock (_lock)
        {
            return _definitions.GetValueOrDefault(definitionId);
        }
    }

    public IEnumerable<EventDefinition> GetAllDefinitions()
    {
        lock (_lock)
        {
            return _definitions.Values.ToList();
        }
    }

    public bool DeleteDefinition(string definitionId)
    {
        lock (_lock)
        {
            return _definitions.Remove(definitionId);
        }
    }
}
