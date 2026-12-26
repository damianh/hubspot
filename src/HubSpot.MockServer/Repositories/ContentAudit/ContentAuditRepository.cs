namespace DamianH.HubSpot.MockServer.Repositories.ContentAudit;

internal class ContentAuditRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly List<ContentAuditEntry> _entries = [];
    private int _nextId = 1;

    public ContentAuditRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public ContentAuditEntry AddEntry(ContentAuditEntry entry)
    {
        lock (_lock)
        {
            entry.Id = (_nextId++).ToString();
            entry.Timestamp = _timeProvider.GetUtcNow().UtcDateTime;
            _entries.Add(entry);
            return entry;
        }
    }

    public List<ContentAuditEntry> GetAll(int offset = 0, int limit = 100)
    {
        lock (_lock)
        {
            return _entries
                .OrderByDescending(e => e.Timestamp)
                .Skip(offset)
                .Take(limit)
                .ToList();
        }
    }

    public List<ContentAuditEntry> GetByObjectId(string objectId)
    {
        lock (_lock)
        {
            return _entries
                .Where(e => e.ObjectId == objectId)
                .OrderByDescending(e => e.Timestamp)
                .ToList();
        }
    }

    public List<ContentAuditEntry> GetByUserId(string userId)
    {
        lock (_lock)
        {
            return _entries
                .Where(e => e.UserId == userId)
                .OrderByDescending(e => e.Timestamp)
                .ToList();
        }
    }

    public int Count()
    {
        lock (_lock)
        {
            return _entries.Count;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _nextId = 1;
        }
    }
}
