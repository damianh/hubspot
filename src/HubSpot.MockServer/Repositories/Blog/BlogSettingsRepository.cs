namespace DamianH.HubSpot.MockServer.Repositories.Blog;

internal class BlogSettingsRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, BlogSettingsData> _settings = new();
    private readonly Dictionary<string, List<BlogSettingsRevision>> _revisions = new();
    private readonly Dictionary<string, List<string>> _languageGroups = new();

    public BlogSettingsRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public BlogSettingsData Create(string blogId, string name, string? language = null)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();
            var settings = new BlogSettingsData
            {
                BlogId = blogId,
                Name = name,
                Language = language ?? "en",
                Created = now,
                Updated = now,
                PublicAccessRules = [],
                HtmlTitle = name,
                Domain = "example.com"
            };
            _settings[blogId] = settings;
            AddRevisionLocked(blogId, settings);
            return settings;
        }
    }

    public BlogSettingsData? Get(string blogId)
    {
        lock (_lock)
        {
            return _settings.GetValueOrDefault(blogId);
        }
    }

    public IEnumerable<BlogSettingsData> List()
    {
        lock (_lock)
        {
            return _settings.Values.OrderBy(s => s.BlogId).ToList();
        }
    }

    public BlogSettingsData? Update(string blogId, Action<BlogSettingsData> updateAction)
    {
        lock (_lock)
        {
            if (!_settings.TryGetValue(blogId, out var settings))
            {
                return null;
            }

            updateAction(settings);
            settings.Updated = _timeProvider.GetUtcNow();
            AddRevisionLocked(blogId, settings);
            return settings;
        }
    }

    public IEnumerable<BlogSettingsRevision> GetRevisions(string blogId)
    {
        lock (_lock)
        {
            return _revisions.TryGetValue(blogId, out var revs) ? revs.ToList() : [];
        }
    }

    public BlogSettingsRevision? GetRevision(string blogId, string revisionId)
    {
        lock (_lock)
        {
            if (!_revisions.TryGetValue(blogId, out var revs))
            {
                return null;
            }

            return revs.FirstOrDefault(r => r.Id == revisionId);
        }
    }

    private void AddRevisionLocked(string blogId, BlogSettingsData settings)
    {
        if (!_revisions.TryGetValue(blogId, out var blogRevisions))
        {
            blogRevisions = [];
            _revisions[blogId] = blogRevisions;
        }

        var revision = new BlogSettingsRevision
        {
            Id = Guid.NewGuid().ToString(),
            BlogId = blogId,
            Timestamp = _timeProvider.GetUtcNow(),
            Name = settings.Name,
            Language = settings.Language
        };
        blogRevisions.Add(revision);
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
}
