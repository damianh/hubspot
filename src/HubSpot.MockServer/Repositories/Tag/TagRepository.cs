namespace DamianH.HubSpot.MockServer.Repositories.Tag;

internal class TagRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, TagData> _tags = new();
    private readonly Dictionary<string, List<string>> _languageGroups = new();
    private int _nextId = 1;

    public TagRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public TagData Create(string name, string? language = null)
    {
        lock (_lock)
        {
            var id = (++_nextId).ToString();
            var now = _timeProvider.GetUtcNow();
            var tag = new TagData
            {
                Id = id,
                Name = name,
                Language = language ?? "en",
                Created = now,
                Updated = now
            };
            _tags[id] = tag;
            return tag;
        }
    }

    public TagData? Get(string id)
    {
        lock (_lock)
        {
            return _tags.GetValueOrDefault(id);
        }
    }

    public IEnumerable<TagData> List(int? limit = null, string? after = null)
    {
        lock (_lock)
        {
            var query = _tags.Values.OrderBy(t => t.Id).AsEnumerable();

            if (after != null)
            {
                query = query.SkipWhile(t => t.Id != after).Skip(1);
            }

            if (limit.HasValue)
            {
                query = query.Take(limit.Value);
            }

            return query.ToList();
        }
    }

    public TagData? Update(string id, string name)
    {
        lock (_lock)
        {
            if (!_tags.TryGetValue(id, out var tag))
            {
                return null;
            }

            tag.Name = name;
            tag.Updated = _timeProvider.GetUtcNow();
            return tag;
        }
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            return _tags.Remove(id);
        }
    }

    public void AttachToLanguageGroup(string primaryId, string variantId)
    {
        lock (_lock)
        {
            if (!_languageGroups.TryGetValue(primaryId, out var group))
            {
                group = [];
                _languageGroups[primaryId] = group;
            }
            if (!group.Contains(variantId))
            {
                group.Add(variantId);
            }
        }
    }

    public void DetachFromLanguageGroup(string id)
    {
        lock (_lock)
        {
            foreach (var group in _languageGroups.Values)
            {
                group.Remove(id);
            }
        }
    }

    public IEnumerable<string> GetLanguageGroup(string id)
    {
        lock (_lock)
        {
            return _languageGroups.TryGetValue(id, out var group) ? group.ToList() : [];
        }
    }
}

public class TagData
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string Language { get; set; } = "en";
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset Updated { get; set; }
}
