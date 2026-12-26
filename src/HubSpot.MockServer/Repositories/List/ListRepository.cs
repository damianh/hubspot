using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Repositories.List;

internal class ListRepository : ISnapshotParticipant
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, ListDefinition> _lists = new();
    private readonly Dictionary<string, HashSet<string>> _memberships = new();
    private long _nextListId = 1;

    public ListRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public string SnapshotKey => "lists";

    private sealed class ListsSnapshot
    {
        public long NextListId { get; set; }
        public List<ListDefinition> Lists { get; set; } = [];
        public Dictionary<string, List<string>> Memberships { get; set; } = [];
    }

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            return JsonSerializer.SerializeToElement(new ListsSnapshot
            {
                NextListId = _nextListId,
                Lists = _lists.Values.ToList(),
                Memberships = _memberships.ToDictionary(kv => kv.Key, kv => kv.Value.ToList())
            });
        }
    }

    public void ImportSnapshot(JsonElement snapshot)
    {
        var data = snapshot.Deserialize<ListsSnapshot>();
        if (data is null) return;

        lock (_lock)
        {
            _lists.Clear();
            _memberships.Clear();
            _nextListId = Math.Max(1, data.NextListId);
            foreach (var l in data.Lists)
            {
                if (l.Id is not null) _lists[l.Id] = l;
            }
            foreach (var (k, v) in data.Memberships)
            {
                _memberships[k] = new HashSet<string>(v, StringComparer.Ordinal);
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _lists.Clear();
            _memberships.Clear();
            _nextListId = 1;
        }
    }

    public ListDefinition CreateList(ListDefinition list)
    {
        lock (_lock)
        {
            list.Id = _nextListId++.ToString();
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            list.CreatedAt = now;
            list.UpdatedAt = now;
            _lists[list.Id] = list;
            _memberships[list.Id] = new HashSet<string>(StringComparer.Ordinal);
            return list;
        }
    }

    public ListDefinition? GetList(string listId)
    {
        lock (_lock)
        {
            return _lists.GetValueOrDefault(listId);
        }
    }

    public IEnumerable<ListDefinition> GetAllLists()
    {
        lock (_lock)
        {
            return _lists.Values.ToList();
        }
    }

    public ListDefinition? UpdateList(string listId, ListDefinition updates)
    {
        lock (_lock)
        {
            if (!_lists.TryGetValue(listId, out var existing))
            {
                return null;
            }

            existing.Name = updates.Name ?? existing.Name;
            existing.FilterBranch = updates.FilterBranch ?? existing.FilterBranch;
            existing.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            return existing;
        }
    }

    public bool DeleteList(string listId)
    {
        lock (_lock)
        {
            _memberships.Remove(listId);
            return _lists.Remove(listId);
        }
    }

    public void AddMemberships(string listId, IEnumerable<string> recordIds)
    {
        lock (_lock)
        {
            if (!_memberships.TryGetValue(listId, out var members))
            {
                return;
            }

            foreach (var id in recordIds)
            {
                members.Add(id);
            }

            if (_lists.TryGetValue(listId, out var list))
            {
                list.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            }
        }
    }

    public void RemoveMemberships(string listId, IEnumerable<string> recordIds)
    {
        lock (_lock)
        {
            if (!_memberships.TryGetValue(listId, out var members))
            {
                return;
            }

            foreach (var id in recordIds)
            {
                members.Remove(id);
            }

            if (_lists.TryGetValue(listId, out var list))
            {
                list.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            }
        }
    }

    public IEnumerable<string> GetMemberships(string listId)
    {
        lock (_lock)
        {
            return _memberships.TryGetValue(listId, out var members)
                ? members.ToList()
                : [];
        }
    }
}
