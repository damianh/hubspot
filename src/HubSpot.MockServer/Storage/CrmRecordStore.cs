using System.Globalization;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Registry;

namespace DamianH.HubSpot.MockServer.Storage;

public sealed record UniquePropertyConflict(string PropertyName, string Value, string ExistingRecordId);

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
        TryCreate(objectTypeId, properties, null, out var created, out _, attribution, explicitId);
        return created!;
    }

    public bool TryCreate(
        string objectTypeId,
        IReadOnlyDictionary<string, string?> properties,
        IReadOnlyCollection<string>? uniquePropertyNames,
        out CrmRecord? created,
        out UniquePropertyConflict? conflict,
        ChangeAttribution? attribution = null,
        string? explicitId = null)
    {
        var source = attribution ?? ChangeAttribution.Api;
        lock (_lock)
        {
            var partition = GetOrCreatePartition(objectTypeId);
            conflict = FindUniqueConflictLocked(partition, properties, uniquePropertyNames, excludeRecordId: null);
            if (conflict is not null)
            {
                created = null;
                return false;
            }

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
            created = record.Clone();
            return true;
        }
    }

    public RecordUpdateResult? Update(
        string objectTypeId,
        string recordId,
        IReadOnlyDictionary<string, string?> properties,
        ChangeAttribution? attribution = null)
    {
        TryUpdate(objectTypeId, recordId, properties, null, out var result, out _, attribution);
        return result;
    }

    public bool TryUpdate(
        string objectTypeId,
        string recordId,
        IReadOnlyDictionary<string, string?> properties,
        IReadOnlyCollection<string>? uniquePropertyNames,
        out RecordUpdateResult? result,
        out UniquePropertyConflict? conflict,
        ChangeAttribution? attribution = null) =>
        TryUpdate(objectTypeId, recordId, properties, uniquePropertyNames, null, out result, out conflict, out _, attribution);

    public bool TryUpdate(
        string objectTypeId,
        string recordId,
        IReadOnlyDictionary<string, string?> properties,
        IReadOnlyCollection<string>? uniquePropertyNames,
        Func<IReadOnlyDictionary<string, string?>, WriteValidationResult>? validate,
        out RecordUpdateResult? result,
        out UniquePropertyConflict? conflict,
        out WriteValidationResult? validationError,
        ChangeAttribution? attribution = null) =>
        TryUpdate(
            objectTypeId,
            recordId,
            _ => properties,
            uniquePropertyNames,
            validate is null ? null : (_, existingProperties) => validate(existingProperties),
            out result,
            out conflict,
            out validationError,
            attribution);

    internal bool TryUpdate(
        string objectTypeId,
        string recordId,
        Func<CrmRecord, IReadOnlyDictionary<string, string?>> computeProperties,
        IReadOnlyCollection<string>? uniquePropertyNames,
        Func<IReadOnlyDictionary<string, string?>, IReadOnlyDictionary<string, string?>, WriteValidationResult>? validate,
        out RecordUpdateResult? result,
        out UniquePropertyConflict? conflict,
        out WriteValidationResult? validationError,
        ChangeAttribution? attribution = null)
    {
        var source = attribution ?? ChangeAttribution.Api;
        lock (_lock)
        {
            if (!_partitions.TryGetValue(objectTypeId, out var partition) ||
                !partition.TryGetValue(recordId, out var record) ||
                record.Archived)
            {
                result = null;
                conflict = null;
                validationError = null;
                return false;
            }

            var properties = computeProperties(record);

            if (validate is not null)
            {
                var validation = validate(properties, record.Properties);
                if (!validation.IsValid)
                {
                    result = null;
                    conflict = null;
                    validationError = validation;
                    return false;
                }
            }

            conflict = FindUniqueConflictLocked(partition, properties, uniquePropertyNames, excludeRecordId: recordId);
            if (conflict is not null)
            {
                result = null;
                validationError = null;
                return false;
            }

            var changes = ApplyPropertyChangesLocked(record, properties, source);
            validationError = null;
            result = new RecordUpdateResult(record.Clone(), changes);
            return true;
        }
    }

    internal bool TryUpdateIfVersionMatches(
        string objectTypeId,
        string recordId,
        long expectedVersion,
        IReadOnlyDictionary<string, string?> properties,
        out RecordUpdateResult? result,
        out bool versionMismatch,
        ChangeAttribution? attribution = null)
    {
        var source = attribution ?? ChangeAttribution.Api;
        lock (_lock)
        {
            if (!_partitions.TryGetValue(objectTypeId, out var partition) ||
                !partition.TryGetValue(recordId, out var record) ||
                record.Archived)
            {
                result = null;
                versionMismatch = false;
                return false;
            }

            if (record.Version != expectedVersion)
            {
                result = null;
                versionMismatch = true;
                return false;
            }

            var changes = ApplyPropertyChangesLocked(record, properties, source);
            versionMismatch = false;
            result = new RecordUpdateResult(record.Clone(), changes);
            return true;
        }
    }

    private List<PropertyChange> ApplyPropertyChangesLocked(
        CrmRecord record,
        IReadOnlyDictionary<string, string?> properties,
        ChangeAttribution source)
    {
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
            record.Version++;
        }

        return changes;
    }

    private static UniquePropertyConflict? FindUniqueConflictLocked(
        Dictionary<string, CrmRecord> partition,
        IReadOnlyDictionary<string, string?> properties,
        IReadOnlyCollection<string>? uniquePropertyNames,
        string? excludeRecordId)
    {
        if (uniquePropertyNames is null || uniquePropertyNames.Count == 0 || properties.Count == 0)
        {
            return null;
        }

        foreach (var uniqueProp in uniquePropertyNames)
        {
            if (!TryGetPropertyCaseInsensitive(properties, uniqueProp, out var incoming) ||
                string.IsNullOrWhiteSpace(incoming))
            {
                continue;
            }

            var normalizedIncoming = incoming.Trim();
            foreach (var existing in partition.Values)
            {
                if (existing.Archived)
                {
                    continue;
                }

                if (excludeRecordId is not null &&
                    string.Equals(existing.Id, excludeRecordId, StringComparison.Ordinal))
                {
                    continue;
                }

                var current = existing.GetEffectivePropertyValue(uniqueProp);
                if (!string.IsNullOrWhiteSpace(current) &&
                    string.Equals(current.Trim(), normalizedIncoming, StringComparison.OrdinalIgnoreCase))
                {
                    return new UniquePropertyConflict(uniqueProp, incoming, existing.Id);
                }
            }
        }

        return null;
    }

    private static bool TryGetPropertyCaseInsensitive(
        IReadOnlyDictionary<string, string?> properties,
        string key,
        out string? value)
    {
        if (properties.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var kv in properties)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }

        value = null;
        return false;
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
            record.Version++;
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
            primary.Version++;
            secondary.Archived = true;
            secondary.ArchivedAt = now;
            secondary.UpdatedAt = now;
            secondary.Version++;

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
