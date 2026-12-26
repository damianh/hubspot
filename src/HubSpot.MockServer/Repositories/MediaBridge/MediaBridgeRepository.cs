namespace DamianH.HubSpot.MockServer.Repositories.MediaBridge;

internal class MediaBridgeRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, MediaAsset> _assets = new();
    private int _nextId = 1;

    public MediaBridgeRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public MediaAsset Create(MediaAsset asset)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            asset.Id = (_nextId++).ToString();
            asset.CreatedAt = now;
            asset.UpdatedAt = now;
            _assets[asset.Id] = asset;
            return asset;
        }
    }

    public MediaAsset? GetById(string id)
    {
        lock (_lock)
        {
            return _assets.GetValueOrDefault(id);
        }
    }

    public List<MediaAsset> GetAll(int offset = 0, int limit = 100)
    {
        lock (_lock)
        {
            return _assets.Values
                .OrderByDescending(a => a.CreatedAt)
                .Skip(offset)
                .Take(limit)
                .ToList();
        }
    }

    public MediaAsset? Update(string id, MediaAsset updatedAsset)
    {
        lock (_lock)
        {
            if (!_assets.ContainsKey(id))
            {
                return null;
            }

            updatedAsset.Id = id;
            updatedAsset.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            _assets[id] = updatedAsset;
            return updatedAsset;
        }
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            return _assets.Remove(id);
        }
    }

    public int Count()
    {
        lock (_lock)
        {
            return _assets.Count;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _assets.Clear();
            _nextId = 1;
        }
    }
}
