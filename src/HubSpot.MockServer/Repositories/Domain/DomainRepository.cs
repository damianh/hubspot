namespace DamianH.HubSpot.MockServer.Repositories.Domain;

internal class DomainRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Domain> _domains = new();
    private int _nextId = 1;

    public DomainRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public Domain Create(Domain domain)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            domain.Id = (_nextId++).ToString();
            domain.Created = now;
            domain.Updated = now;
            _domains[domain.Id] = domain;
            return domain;
        }
    }

    public Domain? GetById(string id)
    {
        lock (_lock)
        {
            return _domains.GetValueOrDefault(id);
        }
    }

    public List<Domain> GetAll(int offset = 0, int limit = 100)
    {
        lock (_lock)
        {
            return _domains.Values
                .OrderBy(d => d.Domain1)
                .Skip(offset)
                .Take(limit)
                .ToList();
        }
    }

    public Domain? Update(string id, Domain updatedDomain)
    {
        lock (_lock)
        {
            if (!_domains.ContainsKey(id))
            {
                return null;
            }

            updatedDomain.Id = id;
            updatedDomain.Updated = _timeProvider.GetUtcNow().UtcDateTime;
            _domains[id] = updatedDomain;
            return updatedDomain;
        }
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            return _domains.Remove(id);
        }
    }

    public int Count()
    {
        lock (_lock)
        {
            return _domains.Count;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _domains.Clear();
            _nextId = 1;
        }
    }
}
