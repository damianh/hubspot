using System.Text.Json.Serialization;

namespace DamianH.HubSpot.MockServer.Storage;

public sealed record PropertyHistoryEntry(
    string Value,
    DateTimeOffset Timestamp,
    string SourceType,
    string SourceId,
    string SourceLabel,
    int UpdatedByUserId = 0);

public sealed class CrmRecord
{
    public required string Id { get; set; }
    public required string ObjectTypeId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public bool Archived { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public List<string> MergedObjectIds { get; set; } = [];
    public Dictionary<string, string?> Properties { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<PropertyHistoryEntry>> PropertyHistory { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    internal long Version { get; set; }

    public CrmRecord Clone() => new()
    {
        Id = Id,
        ObjectTypeId = ObjectTypeId,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        Archived = Archived,
        ArchivedAt = ArchivedAt,
        Version = Version,
        MergedObjectIds = [.. MergedObjectIds],
        Properties = new Dictionary<string, string?>(Properties, StringComparer.OrdinalIgnoreCase),
        PropertyHistory = PropertyHistory.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.ToList(),
            StringComparer.OrdinalIgnoreCase)
    };

    public string? GetEffectivePropertyValue(string propertyName)
    {
        if (Properties.TryGetValue(propertyName, out var val))
        {
            return val;
        }

        return propertyName.ToLowerInvariant() switch
        {
            "hs_object_id" => Id,
            "createdate" => CreatedAt.ToString("O"),
            "hs_lastmodifieddate" or "lastmodifieddate" => UpdatedAt.ToString("O"),
            "hs_merged_object_ids" => MergedObjectIds.Count > 0 ? string.Join(";", MergedObjectIds) : null,
            _ => null
        };
    }

    public Dictionary<string, string> ProjectProperties(IEnumerable<string>? requestedProperties = null)
    {
        if (requestedProperties is null)
        {
            var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in Properties)
            {
                if (v is not null)
                {
                    all[k] = v;
                }
            }

            return all;
        }

        var reqList = requestedProperties as IReadOnlyCollection<string> ?? requestedProperties.ToList();
        if (reqList.Count == 0)
        {
            return ProjectProperties(null);
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in reqList)
        {
            var val = GetEffectivePropertyValue(name);
            if (val is not null)
            {
                result[name] = val;
            }
        }

        return result;
    }
}

public sealed record PropertyChange(string PropertyName, string? OldValue, string? NewValue);

public sealed record RecordUpdateResult(CrmRecord Record, IReadOnlyList<PropertyChange> Changes);
