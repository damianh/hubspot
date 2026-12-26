namespace DamianH.HubSpot.MockServer.Repositories.MarketingEmail;

internal class MarketingEmailRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, MarketingEmail> _emails = new();
    private int _nextId = 1;

    public MarketingEmailRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public MarketingEmail Create(MarketingEmail email)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            email.Id = (_nextId++).ToString();
            email.CreatedAt = now;
            email.UpdatedAt = now;
            _emails[email.Id] = email;
            return email;
        }
    }

    public MarketingEmail? GetById(string id)
    {
        lock (_lock)
        {
            _emails.TryGetValue(id, out var email);
            return email;
        }
    }

    public MarketingEmail Update(string id, MarketingEmail email)
    {
        lock (_lock)
        {
            if (!_emails.ContainsKey(id))
            {
                throw new KeyNotFoundException($"Marketing email {id} not found");
            }

            email.Id = id;
            email.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            _emails[id] = email;
            return email;
        }
    }

    public void Delete(string id)
    {
        lock (_lock)
        {
            _emails.Remove(id);
        }
    }

    public IEnumerable<MarketingEmail> GetAll()
    {
        lock (_lock)
        {
            return _emails.Values.ToList();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _emails.Clear();
            _nextId = 1;
        }
    }
}
