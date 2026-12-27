using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Repositories.Owner;

/// <summary>
/// Repository for managing HubSpot owners (users and teams)
/// </summary>
internal class OwnerRepository : ISnapshotParticipant
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Owner> _owners = new();
    private int _nextId = 1;

    public OwnerRepository(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        SeedDefaultOwners();
    }

    public string SnapshotKey => "owners";

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            return JsonSerializer.SerializeToElement(new { nextId = _nextId, owners = _owners.Values.ToList() });
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        lock (_lock)
        {
            _owners.Clear();
            if (state.TryGetProperty("nextId", out var nid) && nid.TryGetInt32(out var idVal)) _nextId = idVal;
            if (state.TryGetProperty("owners", out var ownersEl) && ownersEl.ValueKind == JsonValueKind.Array)
            {
                var list = ownersEl.Deserialize<List<Owner>>();
                if (list is not null)
                {
                    foreach (var o in list) _owners[o.Id] = o;
                }
            }
            if (_owners.Count == 0) SeedDefaultOwners();
        }
    }

    public void Reset() => Clear();

    private void SeedDefaultOwners()
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // Seed some default users with teams
        var salesTeam = new Team("100", "Sales Team", true);
        var supportTeam = new Team("101", "Support Team", false);

        AddOwner(new Owner("1", "admin@example.com", "Admin", "User", "PERSON", now, now,
            UserId: 1001, UserIdIncludingInactive: 1001));
        AddOwner(new Owner("2", "sales@example.com", "Sales", "Rep", "PERSON", now, now,
            UserId: 1002, UserIdIncludingInactive: 1002, Teams: [salesTeam]));
        AddOwner(new Owner("3", "support@example.com", "Support", "Agent", "PERSON", now, now,
            UserId: 1003, UserIdIncludingInactive: 1003, Teams: [supportTeam]));
        AddOwner(new Owner("100", "sales-team@example.com", "Sales", "Team", "QUEUE", now, now));
    }

    public Owner? GetOwner(string ownerId)
    {
        lock (_lock)
        {
            return _owners.GetValueOrDefault(ownerId);
        }
    }

    public (IReadOnlyList<Owner> Results, string? NextAfter) GetAllOwners(
        string? email = null,
        bool? archived = null,
        string? after = null,
        int? limit = null)
    {
        lock (_lock)
        {
            var query = _owners.Values.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(email))
            {
                query = query.Where(o => o.Email.Contains(email, StringComparison.OrdinalIgnoreCase));
            }

            if (archived.HasValue)
            {
                query = query.Where(o => o.Archived == archived.Value);
            }

            // Order by ID for consistent pagination
            query = query.OrderBy(o => int.Parse(o.Id));

            // Apply pagination using "after" cursor
            if (!string.IsNullOrWhiteSpace(after))
            {
                query = query.SkipWhile(o => o.Id != after).Skip(1);
            }

            var pageSize = limit ?? 100;
            var results = query.Take(pageSize + 1).ToList();

            string? nextAfter = null;
            if (results.Count > pageSize)
            {
                nextAfter = results[pageSize - 1].Id;
                results = results.Take(pageSize).ToList();
            }

            return (results, nextAfter);
        }
    }

    public Owner CreateOwner(
        string email,
        string firstName,
        string lastName,
        string type = "PERSON",
        List<Team>? teams = null)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var id = (++_nextId).ToString();
            var userId = (++_nextId) + 1000;
            var owner = new Owner(id, email, firstName, lastName, type, now, now,
                UserId: userId, UserIdIncludingInactive: userId, Teams: teams);

            AddOwner(owner);
            return owner;
        }
    }

    public Owner? ArchiveOwner(string ownerId)
    {
        lock (_lock)
        {
            if (!_owners.TryGetValue(ownerId, out var owner))
                return null;

            var archived = owner with { Archived = true, UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime };
            _owners[ownerId] = archived;
            return archived;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _owners.Clear();
            _nextId = 1;
            SeedDefaultOwners();
        }
    }

    private void AddOwner(Owner owner) => _owners[owner.Id] = owner;
}
