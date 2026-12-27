namespace DamianH.HubSpot.MockServer.Repositories.Blog;

internal class BlogTagRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, BlogTag> _tags = new();
    private readonly Dictionary<string, List<string>> _languageGroups = new();
    private int _nextId = 1;

    public BlogTagRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public BlogTag Create(BlogTag tag)
    {
        lock (_lock)
        {
            return CreateLocked(tag);
        }
    }

    private BlogTag CreateLocked(BlogTag tag)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        tag.Id = (_nextId++).ToString();
        tag.Created = now;
        tag.Updated = now;
        _tags[tag.Id] = tag;
        return tag;
    }

    public BlogTag? GetById(string id)
    {
        lock (_lock)
        {
            return _tags.GetValueOrDefault(id);
        }
    }

    public List<BlogTag> GetAll(int offset = 0, int limit = 100)
    {
        lock (_lock)
        {
            return _tags.Values
                .OrderBy(t => t.Name)
                .Skip(offset)
                .Take(limit)
                .ToList();
        }
    }

    public BlogTag? Update(string id, BlogTag updatedTag)
    {
        lock (_lock)
        {
            return UpdateLocked(id, updatedTag);
        }
    }

    private BlogTag? UpdateLocked(string id, BlogTag updatedTag)
    {
        if (!_tags.ContainsKey(id))
        {
            return null;
        }

        updatedTag.Id = id;
        updatedTag.Updated = _timeProvider.GetUtcNow().UtcDateTime;
        _tags[id] = updatedTag;
        return updatedTag;
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            return _tags.Remove(id);
        }
    }

    public List<BlogTag> BatchCreate(List<BlogTag> tags)
    {
        lock (_lock)
        {
            return tags.Select(CreateLocked).ToList();
        }
    }

    public List<BlogTag> BatchRead(List<string> ids)
    {
        lock (_lock)
        {
            return ids.Select(id => _tags.GetValueOrDefault(id))
                .Where(t => t != null)
                .Cast<BlogTag>()
                .ToList();
        }
    }

    public List<BlogTag> BatchUpdate(List<BlogTag> tags)
    {
        lock (_lock)
        {
            var results = new List<BlogTag>();
            foreach (var tag in tags)
            {
                if (tag.Id != null)
                {
                    var updated = UpdateLocked(tag.Id, tag);
                    if (updated != null)
                    {
                        results.Add(updated);
                    }
                }
            }
            return results;
        }
    }

    public int BatchDelete(List<string> ids)
    {
        lock (_lock)
        {
            return ids.Count(_tags.Remove);
        }
    }

    public void AttachToLanguageGroup(string tagId, string languageGroupId)
    {
        lock (_lock)
        {
            if (!_languageGroups.TryGetValue(languageGroupId, out var group))
            {
                group = [];
                _languageGroups[languageGroupId] = group;
            }

            if (!group.Contains(tagId))
            {
                group.Add(tagId);
            }
        }
    }

    public void DetachFromLanguageGroup(string tagId)
    {
        lock (_lock)
        {
            foreach (var group in _languageGroups.Values)
            {
                group.Remove(tagId);
            }
        }
    }

    public int Count()
    {
        lock (_lock)
        {
            return _tags.Count;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _tags.Clear();
            _languageGroups.Clear();
            _nextId = 1;
        }
    }
}
