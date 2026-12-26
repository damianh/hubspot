namespace DamianH.HubSpot.MockServer.Repositories.Page;

internal class PageRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Page> _pages = new();
    private readonly Dictionary<string, List<PageRevision>> _revisions = new();
    private readonly Dictionary<string, List<string>> _languageGroups = new();
    private int _nextId = 1;

    public PageRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public Page Create(Page page)
    {
        lock (_lock)
        {
            return CreateLocked(page);
        }
    }

    private Page CreateLocked(Page page)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        page.Id = (_nextId++).ToString();
        page.Created = now;
        page.Updated = now;
        _pages[page.Id] = page;

        AddRevisionLocked(page.Id, page);

        return page;
    }

    public Page? GetById(string id)
    {
        lock (_lock)
        {
            return _pages.GetValueOrDefault(id);
        }
    }

    public List<Page> GetAll(int offset = 0, int limit = 100)
    {
        lock (_lock)
        {
            return _pages.Values
                .OrderByDescending(p => p.Created)
                .Skip(offset)
                .Take(limit)
                .ToList();
        }
    }

    public Page? Update(string id, Page updatedPage)
    {
        lock (_lock)
        {
            return UpdateLocked(id, updatedPage);
        }
    }

    private Page? UpdateLocked(string id, Page updatedPage)
    {
        if (!_pages.ContainsKey(id))
        {
            return null;
        }

        updatedPage.Id = id;
        updatedPage.Updated = _timeProvider.GetUtcNow().UtcDateTime;
        _pages[id] = updatedPage;

        AddRevisionLocked(id, updatedPage);

        return updatedPage;
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            return DeleteLocked(id);
        }
    }

    private bool DeleteLocked(string id)
    {
        var removed = _pages.Remove(id);
        if (removed)
        {
            _revisions.Remove(id);
        }
        return removed;
    }

    public List<Page> BatchCreate(List<Page> pages)
    {
        lock (_lock)
        {
            return pages.Select(CreateLocked).ToList();
        }
    }

    public List<Page> BatchRead(List<string> ids)
    {
        lock (_lock)
        {
            return ids.Select(id => _pages.GetValueOrDefault(id))
                .Where(p => p != null)
                .Cast<Page>()
                .ToList();
        }
    }

    public List<Page> BatchUpdate(List<Page> pages)
    {
        lock (_lock)
        {
            var results = new List<Page>();
            foreach (var page in pages)
            {
                if (page.Id != null)
                {
                    var updated = UpdateLocked(page.Id, page);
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
            return ids.Count(DeleteLocked);
        }
    }

    private void AddRevisionLocked(string pageId, Page page)
    {
        if (!_revisions.TryGetValue(pageId, out var pageRevisions))
        {
            pageRevisions = [];
            _revisions[pageId] = pageRevisions;
        }

        var revision = new PageRevision
        {
            Id = (pageRevisions.Count + 1).ToString(),
            PageId = pageId,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime,
            Content = page
        };

        pageRevisions.Add(revision);
    }

    public List<PageRevision> GetRevisions(string pageId)
    {
        lock (_lock)
        {
            return _revisions.TryGetValue(pageId, out var revs) ? revs.ToList() : [];
        }
    }

    public PageRevision? GetRevisionById(string pageId, string revisionId)
    {
        lock (_lock)
        {
            return _revisions.GetValueOrDefault(pageId)
                ?.FirstOrDefault(r => r.Id == revisionId);
        }
    }

    public Page? RestoreRevision(string pageId, string revisionId)
    {
        lock (_lock)
        {
            var revision = _revisions.GetValueOrDefault(pageId)
                ?.FirstOrDefault(r => r.Id == revisionId);
            if (revision?.Content == null)
            {
                return null;
            }

            return UpdateLocked(pageId, revision.Content);
        }
    }

    public void AttachToLanguageGroup(string pageId, string languageGroupId)
    {
        lock (_lock)
        {
            if (!_languageGroups.TryGetValue(languageGroupId, out var group))
            {
                group = [];
                _languageGroups[languageGroupId] = group;
            }

            if (!group.Contains(pageId))
            {
                group.Add(pageId);
            }
        }
    }

    public void DetachFromLanguageGroup(string pageId)
    {
        lock (_lock)
        {
            foreach (var group in _languageGroups.Values)
            {
                group.Remove(pageId);
            }
        }
    }

    public int Count()
    {
        lock (_lock)
        {
            return _pages.Count;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _pages.Clear();
            _revisions.Clear();
            _languageGroups.Clear();
            _nextId = 1;
        }
    }
}
