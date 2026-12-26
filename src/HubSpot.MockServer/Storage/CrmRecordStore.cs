using System.Globalization;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Storage;

public sealed class CrmRecordStore(TimeProvider timeProvider) : ISnapshotParticipant
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Dictionary<string, CrmRecord>> _partitions = new(StringComparer.OrdinalIgnoreCase);
    private long _nextRecordId = 1;

    public string SnapshotKey => "crmRecords";

    public CrmRecord Create(
        string objectTypeId,
        IReadOnlyDictionary<string, string?> properties,
        ChangeAttribution? attribution = null,
        string? explicitId = null)
    {
        var source = attribution ?? ChangeAttribution.Api;
        lock (_lock)
        {
            var partition = GetOrCreatePartition(objectTypeId);
            var now = timeProvider.GetUtcNow();
            var id = string.IsNullOrWhiteSpace(explicitId)
                ? (_nextRecordId++).ToString(CultureInfo.InvariantCulture)
                : explicitId;

            if (long.TryParse(id, CultureInfo.InvariantCulture, out var numericId) && numericId >= _nextRecordId)
            {
                _nextRecordId = numericId + 1;
            }

            var record = new CrmRecord
            {
                Id = id,
                ObjectTypeId = objectTypeId,
                CreatedAt = now,
                UpdatedAt = now
            };

            foreach (var (key, value) in properties)
            {
                record.Properties[key] = value;
                record.PropertyHistory[key] =
                [
                    new PropertyHistoryEntry(
                        value ?? string.Empty,
                        now,
                        source.SourceType,
                        source.SourceId,
                        source.SourceLabel,
                        source.UpdatedByUserId)
                ];
            }

            partition[id] = record;
            return record.Clone();
        }
    }

    public RecordUpdateResult? Update(
        string objectTypeId,
        string recordId,
        IReadOnlyDictionary<string, string?> properties,
        ChangeAttribution? attribution = null)
    {
        var source = attribution ?? ChangeAttribution.Api;
        lock (_lock)
        {
            if (!_partitions.TryGetValue(objectTypeId, out var partition) ||
                !partition.TryGetValue(recordId, out var record))
            {
                return null;
            }

            var changes = new List<PropertyChange>();
            var now = timeProvider.GetUtcNow();
            if (now <= record.UpdatedAt)
            {
                now = record.UpdatedAt.AddTicks(1);
            }

            foreach (var (key, newValue) in properties)
            {
                record.Properties.TryGetValue(key, out var oldValue);
                if (string.Equals(oldValue, newValue, StringComparison.Ordinal))
                {
                    continue;
                }

                record.Properties[key] = newValue;
                if (!record.PropertyHistory.TryGetValue(key, out var history))
                {
                    history = [];
                    record.PropertyHistory[key] = history;
                }

                history.Add(new PropertyHistoryEntry(
                    newValue ?? string.Empty,
                    now,
                    source.SourceType,
                    source.SourceId,
                    source.SourceLabel,
                    source.UpdatedByUserId));

                changes.Add(new PropertyChange(key, oldValue, newValue));
            }

            if (changes.Count > 0)
            {
                record.UpdatedAt = now;
            }

            return new RecordUpdateResult(record.Clone(), changes);
        }
    }

    public CrmRecord? TryGet(string objectTypeId, string recordId, bool includeArchived = false)
    {
        lock (_lock)
        {
            if (!_partitions.TryGetValue(objectTypeId, out var partition) ||
                !partition.TryGetValue(recordId, out var record))
            {
                return null;
            }

            if (!includeArchived && record.Archived)
            {
                return null;
            }

            return record.Clone();
        }
    }

    public CrmRecord? FindByProperty(string objectTypeId, string propertyName, string propertyValue, bool includeArchived = false)
    {
        lock (_lock)
        {
            if (!_partitions.TryGetValue(objectTypeId, out var partition))
            {
                return null;
            }

            foreach (var record in partition.Values)
            {
                if (!includeArchived && record.Archived)
                {
                    continue;
                }

                var current = record.GetEffectivePropertyValue(propertyName);
                if (string.Equals(current, propertyValue, StringComparison.OrdinalIgnoreCase))
                {
                    return record.Clone();
                }
            }

            return null;
        }
    }

    public IReadOnlyList<CrmRecord> GetAll(string objectTypeId, bool archived = false)
    {
        lock (_lock)
        {
            if (!_partitions.TryGetValue(objectTypeId, out var partition))
            {
                return [];
            }

            return partition.Values
                .Where(r => r.Archived == archived)
                .OrderBy(r => long.TryParse(r.Id, out var n) ? n : long.MaxValue)
                .ThenBy(r => r.Id, StringComparer.Ordinal)
                .Select(r => r.Clone())
                .ToList();
        }
    }

    public (IReadOnlyList<CrmRecord> Items, string? NextAfter) List(
        string objectTypeId,
        int limit = 10,
        string? after = null,
        bool archived = false)
    {
        var all = GetAll(objectTypeId, archived);
        var startIndex = 0;
        if (!string.IsNullOrEmpty(after))
        {
            var idx = -1;
            for (var i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].Id, after, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
            }

            if (idx >= 0)
            {
                startIndex = idx + 1;
            }
        }

        var page = all.Skip(startIndex).Take(limit).ToList();
        var hasMore = startIndex + page.Count < all.Count;
        var nextAfter = hasMore && page.Count > 0 ? page[^1].Id : null;
        return (page, nextAfter);
    }

    public bool Archive(string objectTypeId, string recordId)
    {
        lock (_lock)
        {
            if (!_partitions.TryGetValue(objectTypeId, out var partition) ||
                !partition.TryGetValue(recordId, out var record))
            {
                return false;
            }

            var now = timeProvider.GetUtcNow();
            record.Archived = true;
            record.ArchivedAt = now;
            record.UpdatedAt = now;
            return true;
        }
    }

    public RecordUpdateResult? Merge(
        string objectTypeId,
        string primaryRecordId,
        string secondaryRecordId,
        ChangeAttribution? attribution = null)
    {
        var source = attribution ?? ChangeAttribution.Merge;
        if (string.Equals(primaryRecordId, secondaryRecordId, StringComparison.Ordinal))
        {
            return null;
        }

        lock (_lock)
        {
            if (!_partitions.TryGetValue(objectTypeId, out var partition) ||
                !partition.TryGetValue(primaryRecordId, out var primary) ||
                !partition.TryGetValue(secondaryRecordId, out var secondary) ||
                primary.Archived || secondary.Archived)
            {
                return null;
            }

            var now = timeProvider.GetUtcNow();
            if (now <= primary.UpdatedAt)
            {
                now = primary.UpdatedAt.AddTicks(1);
            }

            var changes = new List<PropertyChange>();
            foreach (var (key, value) in secondary.Properties)
            {
                if (!primary.Properties.TryGetValue(key, out var existing) || string.IsNullOrEmpty(existing))
                {
                    if (!string.IsNullOrEmpty(value))
                    {
                        primary.Properties[key] = value;
                        if (!primary.PropertyHistory.TryGetValue(key, out var history))
                        {
                            history = [];
                            primary.PropertyHistory[key] = history;
                        }

                        history.Add(new PropertyHistoryEntry(
                            value,
                            now,
                            source.SourceType,
                            source.SourceId,
                            source.SourceLabel,
                            source.UpdatedByUserId));
                        changes.Add(new PropertyChange(key, existing, value));
                    }
                }
            }

            if (!primary.MergedObjectIds.Contains(secondaryRecordId, StringComparer.Ordinal))
            {
                primary.MergedObjectIds.Add(secondaryRecordId);
            }

            foreach (var previouslyMerged in secondary.MergedObjectIds)
            {
                if (!primary.MergedObjectIds.Contains(previouslyMerged, StringComparer.Ordinal))
                {
                    primary.MergedObjectIds.Add(previouslyMerged);
                }
            }

            primary.UpdatedAt = now;
            secondary.Archived = true;
            secondary.ArchivedAt = now;
            secondary.UpdatedAt = now;

            return new RecordUpdateResult(primary.Clone(), changes);
        }
    }

    public Dictionary<string, int> GetRecordCountsByType()
    {
        lock (_lock)
        {
            return _partitions.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.Values.Count(r => !r.Archived),
                StringComparer.OrdinalIgnoreCase);
        }
    }

    private Dictionary<string, CrmRecord> GetOrCreatePartition(string objectTypeId)
    {
        if (!_partitions.TryGetValue(objectTypeId, out var partition))
        {
            partition = new Dictionary<string, CrmRecord>(StringComparer.OrdinalIgnoreCase);
            _partitions[objectTypeId] = partition;
        }

        return partition;
    }

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            var data = new CrmStoreSnapshotData
            {
                NextRecordId = _nextRecordId,
                Records = _partitions.Values.SelectMany(p => p.Values).Select(r => r.Clone()).ToList()
            };
            return JsonSerializer.SerializeToElement(data);
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        var data = JsonSerializer.Deserialize<CrmStoreSnapshotData>(state.GetRawText());
        if (data is null)
        {
            return;
        }

        lock (_lock)
        {
            _partitions.Clear();
            _nextRecordId = data.NextRecordId;
            foreach (var rec in data.Records)
            {
                var partition = GetOrCreatePartition(rec.ObjectTypeId);
                partition[rec.Id] = rec.Clone();
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _partitions.Clear();
            _nextRecordId = 1;
        }
    }

    private sealed class CrmStoreSnapshotData
    {
        public long NextRecordId { get; set; } = 1;
        public List<CrmRecord> Records { get; set; } = [];
    }
}
