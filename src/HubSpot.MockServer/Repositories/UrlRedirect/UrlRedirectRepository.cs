namespace DamianH.HubSpot.MockServer.Repositories.UrlRedirect;

internal class UrlRedirectRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, UrlRedirect> _redirects = new();
    private int _nextId = 1;

    public UrlRedirectRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public UrlRedirect Create(UrlRedirect redirect)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            redirect.Id = (_nextId++).ToString();
            redirect.Created = now;
            redirect.Updated = now;
            _redirects[redirect.Id] = redirect;
            return redirect;
        }
    }

    public UrlRedirect? GetById(string id)
    {
        lock (_lock)
        {
            return _redirects.GetValueOrDefault(id);
        }
    }

    public List<UrlRedirect> GetAll(int offset = 0, int limit = 100)
    {
        lock (_lock)
        {
            return _redirects.Values
                .OrderBy(r => r.RoutePrefix)
                .Skip(offset)
                .Take(limit)
                .ToList();
        }
    }

    public UrlRedirect? Update(string id, UrlRedirect updatedRedirect)
    {
        lock (_lock)
        {
            if (!_redirects.ContainsKey(id))
            {
                return null;
            }

            updatedRedirect.Id = id;
            updatedRedirect.Updated = _timeProvider.GetUtcNow().UtcDateTime;
            _redirects[id] = updatedRedirect;
            return updatedRedirect;
        }
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            return _redirects.Remove(id);
        }
    }

    public int Count()
    {
        lock (_lock)
        {
            return _redirects.Count;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _redirects.Clear();
            _nextId = 1;
        }
    }
}
