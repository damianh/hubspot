namespace DamianH.HubSpot.MockServer.Repositories.Blog;

internal class BlogAuthorRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, BlogAuthor> _authors = new();
    private readonly Dictionary<string, List<string>> _languageGroups = new();
    private int _nextId = 1;

    public BlogAuthorRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public BlogAuthor Create(BlogAuthor author)
    {
        lock (_lock)
        {
            return CreateLocked(author);
        }
    }

    private BlogAuthor CreateLocked(BlogAuthor author)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        author.Id = (_nextId++).ToString();
        author.Created = now;
        author.Updated = now;
        _authors[author.Id] = author;
        return author;
    }

    public BlogAuthor? GetById(string id)
    {
        lock (_lock)
        {
            return _authors.GetValueOrDefault(id);
        }
    }

    public List<BlogAuthor> GetAll(int offset = 0, int limit = 100)
    {
        lock (_lock)
        {
            return _authors.Values
                .OrderBy(a => a.FullName)
                .Skip(offset)
                .Take(limit)
                .ToList();
        }
    }

    public BlogAuthor? Update(string id, BlogAuthor updatedAuthor)
    {
        lock (_lock)
        {
            return UpdateLocked(id, updatedAuthor);
        }
    }

    private BlogAuthor? UpdateLocked(string id, BlogAuthor updatedAuthor)
    {
        if (!_authors.ContainsKey(id))
        {
            return null;
        }

        updatedAuthor.Id = id;
        updatedAuthor.Updated = _timeProvider.GetUtcNow().UtcDateTime;
        _authors[id] = updatedAuthor;
        return updatedAuthor;
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            return _authors.Remove(id);
        }
    }

    public List<BlogAuthor> BatchCreate(List<BlogAuthor> authors)
    {
        lock (_lock)
        {
            return authors.Select(CreateLocked).ToList();
        }
    }

    public List<BlogAuthor> BatchRead(List<string> ids)
    {
        lock (_lock)
        {
            return ids.Select(id => _authors.GetValueOrDefault(id))
                .Where(a => a != null)
                .Cast<BlogAuthor>()
                .ToList();
        }
    }

    public List<BlogAuthor> BatchUpdate(List<BlogAuthor> authors)
    {
        lock (_lock)
        {
            var results = new List<BlogAuthor>();
            foreach (var author in authors)
            {
                if (author.Id != null)
                {
                    var updated = UpdateLocked(author.Id, author);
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
            return ids.Count(_authors.Remove);
        }
    }

    public void AttachToLanguageGroup(string authorId, string languageGroupId)
    {
        lock (_lock)
        {
            if (!_languageGroups.TryGetValue(languageGroupId, out var group))
            {
                group = [];
                _languageGroups[languageGroupId] = group;
            }

            if (!group.Contains(authorId))
            {
                group.Add(authorId);
            }
        }
    }

    public void DetachFromLanguageGroup(string authorId)
    {
        lock (_lock)
        {
            foreach (var group in _languageGroups.Values)
            {
                group.Remove(authorId);
            }
        }
    }

    public int Count()
    {
        lock (_lock)
        {
            return _authors.Count;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _authors.Clear();
            _languageGroups.Clear();
            _nextId = 1;
        }
    }
}
