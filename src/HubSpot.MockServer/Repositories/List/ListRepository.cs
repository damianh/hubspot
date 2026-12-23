using System.Collections.Concurrent;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Repositories.List;

internal class ListRepository : ISnapshotParticipant
{
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, ListDefinition> _lists = new();
    private readonly ConcurrentDictionary<string, HashSet<string>> _memberships = new();
    private long _nextListId = 1;

    public ListRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public string SnapshotKey => "lists";

    private sealed class ListsSnapshot
    {
        public long NextListId { get; set; }
        public List<ListDefinition> Lists { get; set; } = [];
        public Dictionary<string, List<string>> Memberships { get; set; } = [];
    }

    public JsonElement ExportSnapshot() =>
        JsonSerializer.SerializeToElement(new ListsSnapshot
        {
            NextListId = _nextListId,
            Lists = _lists.Values.ToList(),
            Memberships = _memberships.ToDictionary(kv => kv.Key, kv => kv.Value.ToList())
        });

    public void ImportSnapshot(JsonElement snapshot)
    {
        var data = snapshot.Deserialize<ListsSnapshot>();
        if (data is null) return;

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

    public void Reset()
    {
        _lists.Clear();
        _memberships.Clear();
        _nextListId = 1;
    }

    public ListDefinition CreateList(ListDefinition list)
    {
        list.Id = _nextListId++.ToString();
        list.CreatedAt = _timeProvider.GetUtcNow().UtcDateTime;
        list.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
        _lists[list.Id] = list;
        _memberships[list.Id] = [];
        return list;
    }

    public ListDefinition? GetList(string listId) => _lists.GetValueOrDefault(listId);

    public IEnumerable<ListDefinition> GetAllLists() => _lists.Values.ToList();

    public ListDefinition? UpdateList(string listId, ListDefinition updates)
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

    public bool DeleteList(string listId)
    {
        _memberships.TryRemove(listId, out _);
        return _lists.TryRemove(listId, out _);
    }

    public void AddMemberships(string listId, IEnumerable<string> recordIds)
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

    public void RemoveMemberships(string listId, IEnumerable<string> recordIds)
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

    public IEnumerable<string> GetMemberships(string listId) => _memberships.TryGetValue(listId, out var members)
            ? members.ToList()
            : Enumerable.Empty<string>();
}
