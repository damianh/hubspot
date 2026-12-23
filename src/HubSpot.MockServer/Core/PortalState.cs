using System.Text.Json;
using System.Text.Json.Serialization;

namespace DamianH.HubSpot.MockServer.Core;

public sealed class PortalState
{
    private static readonly JsonSerializerOptions SnapshotJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly Lock _lock = new();
    private readonly List<ISnapshotParticipant> _participants;
    private readonly SimulatorClock _clock;
    private readonly HubSpotSimulatorOptions _options;

    public PortalState(
        SimulatorClock clock,
        HubSpotSimulatorOptions options,
        IEnumerable<ISnapshotParticipant> participants)
    {
        _clock = clock;
        _options = options;
        _participants = participants
            .OrderBy(GetRestorePriority)
            .ThenBy(p => p.SnapshotKey, StringComparer.Ordinal)
            .ToList();
    }

    public long PortalId => _options.PortalId;

    public PortalSnapshot ExportSnapshot()
    {
        lock (_lock)
        {
            var sections = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var participant in _participants)
            {
                sections[participant.SnapshotKey] = participant.ExportSnapshot();
            }

            return new PortalSnapshot
            {
                Version = 1,
                PortalId = _options.PortalId,
                ExportedAt = _clock.GetUtcNow(),
                ClockFrozen = _clock.IsFrozen,
                ClockUtcNow = _clock.GetUtcNow(),
                Sections = sections
            };
        }
    }

    public string ExportJson() => JsonSerializer.Serialize(ExportSnapshot(), SnapshotJsonOptions);

    public void ImportSnapshot(PortalSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_lock)
        {
            if (snapshot.ClockUtcNow.HasValue)
            {
                if (snapshot.ClockFrozen)
                {
                    _clock.Freeze(snapshot.ClockUtcNow.Value);
                }
                else
                {
                    _clock.Unfreeze();
                    _clock.SetUtcNow(snapshot.ClockUtcNow.Value);
                }
            }

            foreach (var participant in _participants)
            {
                participant.Reset();
            }

            foreach (var participant in _participants)
            {
                if (snapshot.Sections.TryGetValue(participant.SnapshotKey, out var section))
                {
                    participant.ImportSnapshot(section);
                }
            }
        }
    }

    public void ImportJson(string json)
    {
        var snapshot = JsonSerializer.Deserialize<PortalSnapshot>(json, SnapshotJsonOptions)
            ?? throw new InvalidOperationException("Failed to deserialize portal snapshot JSON.");
        ImportSnapshot(snapshot);
    }

    public void Reset()
    {
        lock (_lock)
        {
            _clock.Reset();
            foreach (var participant in _participants)
            {
                participant.Reset();
            }
        }
    }

    public IReadOnlyList<string> GetParticipantKeys() =>
        _participants.Select(p => p.SnapshotKey).ToList();

    private static int GetRestorePriority(ISnapshotParticipant participant) => participant.SnapshotKey switch
    {
        "objectTypeRegistry" => 0,
        "crmRecords" => 1,
        "associations" => 2,
        "lists" => 3,
        "workflows" => 4,
        "webhooks" => 5,
        _ => 10
    };
}

public sealed class PortalSnapshot
{
    public int Version { get; set; } = 1;
    public long PortalId { get; set; }
    public DateTimeOffset ExportedAt { get; set; }
    public bool ClockFrozen { get; set; }
    public DateTimeOffset? ClockUtcNow { get; set; }
    public Dictionary<string, JsonElement> Sections { get; set; } = new(StringComparer.Ordinal);
}
