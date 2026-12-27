namespace DamianH.HubSpot.MockServer.Repositories.MarketingEvent;

internal class MarketingEventRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, MarketingEvent> _events = new();
    private int _nextId = 1;

    public MarketingEventRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public MarketingEvent Create(MarketingEvent marketingEvent)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            marketingEvent.Id = (_nextId++).ToString();
            marketingEvent.CreatedAt = now;
            marketingEvent.UpdatedAt = now;
            _events[marketingEvent.Id] = marketingEvent;
            return marketingEvent;
        }
    }

    public MarketingEvent? GetById(string id)
    {
        lock (_lock)
        {
            _events.TryGetValue(id, out var marketingEvent);
            return marketingEvent;
        }
    }

    public MarketingEvent Update(string id, MarketingEvent marketingEvent)
    {
        lock (_lock)
        {
            if (!_events.ContainsKey(id))
            {
                throw new KeyNotFoundException($"Marketing event {id} not found");
            }

            marketingEvent.Id = id;
            marketingEvent.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            _events[id] = marketingEvent;
            return marketingEvent;
        }
    }

    public void Delete(string id)
    {
        lock (_lock)
        {
            _events.Remove(id);
        }
    }

    public IEnumerable<MarketingEvent> GetAll()
    {
        lock (_lock)
        {
            return _events.Values.ToList();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _events.Clear();
            _nextId = 1;
        }
    }
}
