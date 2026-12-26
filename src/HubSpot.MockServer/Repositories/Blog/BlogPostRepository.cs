namespace DamianH.HubSpot.MockServer.Repositories.Blog;

internal class BlogPostRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, BlogPost> _posts = new();
    private readonly Dictionary<string, List<BlogPostRevision>> _revisions = new();
    private readonly Dictionary<string, List<string>> _languageGroups = new();
    private int _nextId = 1;

    public BlogPostRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public BlogPost Create(BlogPost post)
    {
        lock (_lock)
        {
            return CreateLocked(post);
        }
    }

    private BlogPost CreateLocked(BlogPost post)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        post.Id = (_nextId++).ToString();
        post.Created = now;
        post.Updated = now;
        _posts[post.Id] = post;

        AddRevisionLocked(post.Id, post);

        return post;
    }

    public BlogPost? GetById(string id)
    {
        lock (_lock)
        {
            return _posts.GetValueOrDefault(id);
        }
    }

    public List<BlogPost> GetAll(int offset = 0, int limit = 100)
    {
        lock (_lock)
        {
            return _posts.Values
                .OrderByDescending(p => p.Created)
                .Skip(offset)
                .Take(limit)
                .ToList();
        }
    }

    public BlogPost? Update(string id, BlogPost updatedPost)
    {
        lock (_lock)
        {
            return UpdateLocked(id, updatedPost);
        }
    }

    private BlogPost? UpdateLocked(string id, BlogPost updatedPost)
    {
        if (!_posts.ContainsKey(id))
        {
            return null;
        }

        updatedPost.Id = id;
        updatedPost.Updated = _timeProvider.GetUtcNow().UtcDateTime;
        _posts[id] = updatedPost;

        AddRevisionLocked(id, updatedPost);

        return updatedPost;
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
        var removed = _posts.Remove(id);
        if (removed)
        {
            _revisions.Remove(id);
        }
        return removed;
    }

    public List<BlogPost> BatchCreate(List<BlogPost> posts)
    {
        lock (_lock)
        {
            return posts.Select(CreateLocked).ToList();
        }
    }

    public List<BlogPost> BatchRead(List<string> ids)
    {
        lock (_lock)
        {
            return ids.Select(id => _posts.GetValueOrDefault(id))
                .Where(p => p != null)
                .Cast<BlogPost>()
                .ToList();
        }
    }

    public List<BlogPost> BatchUpdate(List<BlogPost> posts)
    {
        lock (_lock)
        {
            var results = new List<BlogPost>();
            foreach (var post in posts)
            {
                if (post.Id != null)
                {
                    var updated = UpdateLocked(post.Id, post);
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

    private void AddRevisionLocked(string postId, BlogPost post)
    {
        if (!_revisions.TryGetValue(postId, out var postRevisions))
        {
            postRevisions = [];
            _revisions[postId] = postRevisions;
        }

        var revision = new BlogPostRevision
        {
            Id = (postRevisions.Count + 1).ToString(),
            PostId = postId,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime,
            Content = post
        };

        postRevisions.Add(revision);
    }

    public List<BlogPostRevision> GetRevisions(string postId)
    {
        lock (_lock)
        {
            return _revisions.TryGetValue(postId, out var revs) ? revs.ToList() : [];
        }
    }

    public BlogPostRevision? GetRevisionById(string postId, string revisionId)
    {
        lock (_lock)
        {
            return _revisions.GetValueOrDefault(postId)
                ?.FirstOrDefault(r => r.Id == revisionId);
        }
    }

    public BlogPost? RestoreRevision(string postId, string revisionId)
    {
        lock (_lock)
        {
            var revision = _revisions.GetValueOrDefault(postId)
                ?.FirstOrDefault(r => r.Id == revisionId);
            if (revision?.Content == null)
            {
                return null;
            }

            return UpdateLocked(postId, revision.Content);
        }
    }

    public void AttachToLanguageGroup(string postId, string languageGroupId)
    {
        lock (_lock)
        {
            if (!_languageGroups.TryGetValue(languageGroupId, out var group))
            {
                group = [];
                _languageGroups[languageGroupId] = group;
            }

            if (!group.Contains(postId))
            {
                group.Add(postId);
            }
        }
    }

    public void DetachFromLanguageGroup(string postId)
    {
        lock (_lock)
        {
            foreach (var group in _languageGroups.Values)
            {
                group.Remove(postId);
            }
        }
    }

    public List<BlogPost> GetLanguageVariants(string postId)
    {
        lock (_lock)
        {
            var post = _posts.GetValueOrDefault(postId);
            if (post?.Language == null)
            {
                return [];
            }

            var groupId = _languageGroups
                .FirstOrDefault(g => g.Value.Contains(postId))
                .Key;

            if (groupId == null)
            {
                return [post];
            }

            return _languageGroups[groupId]
                .Select(id => _posts.GetValueOrDefault(id))
                .Where(p => p != null)
                .Cast<BlogPost>()
                .ToList();
        }
    }

    public int Count()
    {
        lock (_lock)
        {
            return _posts.Count;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _posts.Clear();
            _revisions.Clear();
            _languageGroups.Clear();
            _nextId = 1;
        }
    }
}
