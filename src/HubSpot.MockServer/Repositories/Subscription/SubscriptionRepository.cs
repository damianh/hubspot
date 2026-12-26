namespace DamianH.HubSpot.MockServer.Repositories.Subscription;

internal class SubscriptionRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Subscription> _subscriptions = new();
    private readonly Dictionary<string, SubscriptionDefinition> _definitions = new();
    private int _nextSubscriptionId = 1;
    private int _nextDefinitionId = 1;

    public SubscriptionRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public Subscription CreateSubscription(Subscription subscription)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            subscription.Id = (_nextSubscriptionId++).ToString();
            subscription.CreatedAt = now;
            subscription.UpdatedAt = now;
            _subscriptions[subscription.Id] = subscription;
            return subscription;
        }
    }

    public Subscription? GetSubscriptionById(string id)
    {
        lock (_lock)
        {
            _subscriptions.TryGetValue(id, out var subscription);
            return subscription;
        }
    }

    public Subscription UpdateSubscription(string id, Subscription subscription)
    {
        lock (_lock)
        {
            if (!_subscriptions.ContainsKey(id))
            {
                throw new KeyNotFoundException($"Subscription {id} not found");
            }

            subscription.Id = id;
            subscription.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            _subscriptions[id] = subscription;
            return subscription;
        }
    }

    public void DeleteSubscription(string id)
    {
        lock (_lock)
        {
            _subscriptions.Remove(id);
        }
    }

    public IEnumerable<Subscription> GetAllSubscriptions()
    {
        lock (_lock)
        {
            return _subscriptions.Values.ToList();
        }
    }

    public SubscriptionDefinition CreateDefinition(SubscriptionDefinition definition)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            definition.Id = (_nextDefinitionId++).ToString();
            definition.CreatedAt = now;
            definition.UpdatedAt = now;
            _definitions[definition.Id] = definition;
            return definition;
        }
    }

    public SubscriptionDefinition? GetDefinitionById(string id)
    {
        lock (_lock)
        {
            _definitions.TryGetValue(id, out var definition);
            return definition;
        }
    }

    public IEnumerable<SubscriptionDefinition> GetAllDefinitions()
    {
        lock (_lock)
        {
            return _definitions.Values.ToList();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _subscriptions.Clear();
            _definitions.Clear();
            _nextSubscriptionId = 1;
            _nextDefinitionId = 1;
        }
    }
}
