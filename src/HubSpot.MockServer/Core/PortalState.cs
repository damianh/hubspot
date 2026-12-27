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

    private readonly PortalConcurrencyGate _gate;
    private readonly List<ISnapshotParticipant> _participants;
    private readonly SimulatorClock _clock;
    private readonly HubSpotSimulatorOptions _options;

    public PortalState(
        PortalConcurrencyGate gate,
        SimulatorClock clock,
        HubSpotSimulatorOptions options,
        IEnumerable<ISnapshotParticipant> participants)
    {
        _gate = gate;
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
        using var _ = _gate.EnterWrite();
        return ExportSnapshotCore();
    }

    public string ExportJson() => JsonSerializer.Serialize(ExportSnapshot(), SnapshotJsonOptions);

    public void ImportSnapshot(PortalSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Sections is null)
        {
            throw new InvalidOperationException("Snapshot sections object is required.");
        }

        using var _ = _gate.EnterWrite();
        var previous = ExportSnapshotCore();
        try
        {
            ApplySnapshotCore(snapshot, alwaysRestorePortalId: false);
        }
        catch
        {
            ApplySnapshotCore(previous, alwaysRestorePortalId: true);
            throw;
        }
    }

    private PortalSnapshot ExportSnapshotCore()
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

    private void ApplySnapshotCore(PortalSnapshot snapshot, bool alwaysRestorePortalId)
    {
        _gate.AdvanceGeneration();

        if (alwaysRestorePortalId || snapshot.PortalId != 0)
        {
            _options.PortalId = snapshot.PortalId;
        }

        foreach (var participant in _participants)
        {
            participant.Reset();
        }

        if (snapshot.ClockUtcNow.HasValue)
        {
            _clock.Restore(snapshot.ClockUtcNow.Value, snapshot.ClockFrozen);
        }

        foreach (var participant in _participants)
        {
            if (snapshot.Sections.TryGetValue(participant.SnapshotKey, out var section))
            {
                participant.ImportSnapshot(section);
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
        using var _ = _gate.EnterWrite();
        _gate.AdvanceGeneration();
        foreach (var participant in _participants)
        {
            participant.Reset();
        }

        _clock.Reset();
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
