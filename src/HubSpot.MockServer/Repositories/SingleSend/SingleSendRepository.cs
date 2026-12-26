namespace DamianH.HubSpot.MockServer.Repositories.SingleSend;

internal class SingleSendRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, SingleSendEmail> _emails = new();
    private int _nextId = 1;

    public SingleSendRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public SingleSendEmail Create(SingleSendEmail email)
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

    public SingleSendEmail? GetById(string id)
    {
        lock (_lock)
        {
            _emails.TryGetValue(id, out var email);
            return email;
        }
    }

    public SingleSendEmail Update(string id, SingleSendEmail email)
    {
        lock (_lock)
        {
            if (!_emails.ContainsKey(id))
            {
                throw new KeyNotFoundException($"Single send email {id} not found");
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

    public IEnumerable<SingleSendEmail> GetAll()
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
