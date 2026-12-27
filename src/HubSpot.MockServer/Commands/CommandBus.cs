using System.Globalization;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Events;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Storage;

namespace DamianH.HubSpot.MockServer.Commands;

public sealed record InlineAssociationInput(string ToObjectId, int TypeId, string? Category = null);

public sealed record CommandResult<T>(
    bool IsSuccess,
    T? Value,
    WriteValidationResult? ValidationError = null,
    bool NotFound = false)
{
    public static CommandResult<T> Ok(T value) => new(true, value);
    public static CommandResult<T> Invalid(WriteValidationResult error) => new(false, default, error);
    public static CommandResult<T> Missing() => new(false, default, null, true);
}

public sealed class CommandBus(
    PortalConcurrencyGate gate,
    ObjectTypeRegistry registry,
    CrmRecordStore recordStore,
    AssociationGraph associationGraph,
    DomainEventBus eventBus)
{
    private readonly Lock _upsertLock = new();

    public CommandResult<CrmRecord> CreateRecord(
        string objectTypeOrAlias,
        IReadOnlyDictionary<string, string?> properties,
        IReadOnlyList<InlineAssociationInput>? inlineAssociations = null,
        ChangeAttribution? attribution = null,
        string? correlationId = null,
        string? causationId = null,
        int depth = 0,
        bool allowSystemWrite = false,
        string? explicitId = null)
    {
        using var _ = gate.EnterRead();
        var validation = registry.ValidateWrite(objectTypeOrAlias, properties, isCreate: true, allowSystemWrite: allowSystemWrite);
        if (!validation.IsValid)
        {
            return CommandResult<CrmRecord>.Invalid(validation);
        }

        var canonicalTypeId = registry.ResolveOrFallback(objectTypeOrAlias);
        if (inlineAssociations is { Count: > 0 })
        {
            foreach (var assoc in inlineAssociations)
            {
                var targetTypeId = associationGraph.ResolveTargetObjectTypeId(canonicalTypeId, assoc.TypeId)
                    ?? canonicalTypeId;
                if (!associationGraph.TryValidateAssociationType(canonicalTypeId, targetTypeId, assoc.TypeId, assoc.Category, out var assocError))
                {
                    return CommandResult<CrmRecord>.Invalid(
                        WriteValidationResult.InvalidRequest(assocError ?? "Invalid association type."));
                }
            }
        }

        var source = attribution ?? ChangeAttribution.Api;
        var uniqueProperties = registry.GetUniquePropertyNames(canonicalTypeId);
        if (!recordStore.TryCreate(canonicalTypeId, properties, uniqueProperties, out var record, out var conflict, source, explicitId))
        {
            return CommandResult<CrmRecord>.Invalid(
                WriteValidationResult.Conflict(conflict!.PropertyName, conflict.Value, conflict.ExistingRecordId, canonicalTypeId));
        }

        var createdEvent = eventBus.Publish(
            "record.created",
            source,
            canonicalTypeId,
            record!.Id,
            new Dictionary<string, string?>(record.Properties, StringComparer.OrdinalIgnoreCase),
            correlationId,
            causationId,
            depth);

        if (inlineAssociations is { Count: > 0 })
        {
            foreach (var assoc in inlineAssociations)
            {
                var targetTypeId = associationGraph.ResolveTargetObjectTypeId(canonicalTypeId, assoc.TypeId)
                    ?? canonicalTypeId;
                CreateAssociation(
                    canonicalTypeId,
                    record.Id,
                    targetTypeId,
                    assoc.ToObjectId,
                    assoc.TypeId,
                    assoc.Category,
                    null,
                    source,
                    createdEvent.CorrelationId,
                    createdEvent.EventId,
                    depth + 1);
            }
        }

        // Re-read in case reactive calculated/workflow subscribers mutated properties synchronously
        var fresh = recordStore.TryGet(canonicalTypeId, record.Id) ?? record;
        return CommandResult<CrmRecord>.Ok(fresh);
    }

    public CommandResult<CrmRecord> UpdateRecord(
        string objectTypeOrAlias,
        string recordId,
        IReadOnlyDictionary<string, string?> properties,
        ChangeAttribution? attribution = null,
        string? correlationId = null,
        string? causationId = null,
        int depth = 0,
        bool allowSystemWrite = false) =>
        UpdateRecordCore(
            objectTypeOrAlias,
            recordId,
            _ => properties,
            attribution,
            correlationId,
            causationId,
            depth,
            allowSystemWrite);

    public CommandResult<CrmRecord> IncrementProperty(
        string objectTypeOrAlias,
        string recordId,
        string propertyName,
        decimal delta,
        out string? formattedNewValue,
        ChangeAttribution? attribution = null,
        string? correlationId = null,
        string? causationId = null,
        int depth = 0,
        bool allowSystemWrite = false)
    {
        string? computed = null;
        var result = UpdateRecordCore(
            objectTypeOrAlias,
            recordId,
            record =>
            {
                var currentStr = record.GetEffectivePropertyValue(propertyName);
                var currentVal = decimal.TryParse(currentStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : 0m;
                var nextVal = currentVal + delta;
                computed = nextVal.ToString(CultureInfo.InvariantCulture);
                return new Dictionary<string, string?> { [propertyName] = computed };
            },
            attribution,
            correlationId,
            causationId,
            depth,
            allowSystemWrite);

        formattedNewValue = result.IsSuccess ? computed : null;
        return result;
    }

    private CommandResult<CrmRecord> UpdateRecordCore(
        string objectTypeOrAlias,
        string recordId,
        Func<CrmRecord, IReadOnlyDictionary<string, string?>> computeProperties,
        ChangeAttribution? attribution,
        string? correlationId,
        string? causationId,
        int depth,
        bool allowSystemWrite)
    {
        using var _ = gate.EnterRead();
        var canonicalTypeId = registry.ResolveOrFallback(objectTypeOrAlias);
        var source = attribution ?? ChangeAttribution.Api;
        var uniqueProperties = registry.GetUniquePropertyNames(canonicalTypeId);

        if (!recordStore.TryUpdate(
                canonicalTypeId,
                recordId,
                computeProperties,
                uniqueProperties,
                (properties, existingProperties) => registry.ValidateWrite(
                    objectTypeOrAlias,
                    properties,
                    isCreate: false,
                    allowSystemWrite: allowSystemWrite,
                    existingProperties: existingProperties),
                out var updateResult,
                out var conflict,
                out var validationError,
                source))
        {
            if (validationError is not null)
            {
                return CommandResult<CrmRecord>.Invalid(validationError);
            }

            return conflict is not null
                ? CommandResult<CrmRecord>.Invalid(
                    WriteValidationResult.Conflict(conflict.PropertyName, conflict.Value, conflict.ExistingRecordId, canonicalTypeId))
                : CommandResult<CrmRecord>.Missing();
        }

        var effectiveCorrelation = correlationId ?? Guid.NewGuid().ToString("N");
        foreach (var change in updateResult!.Changes)
        {
            eventBus.Publish(
                "record.propertyChanged",
                source,
                canonicalTypeId,
                recordId,
                new Dictionary<string, string?>
                {
                    ["propertyName"] = change.PropertyName,
                    ["oldValue"] = change.OldValue,
                    ["newValue"] = change.NewValue
                },
                effectiveCorrelation,
                causationId,
                depth);
        }

        var fresh = recordStore.TryGet(canonicalTypeId, recordId) ?? updateResult.Record;
        return CommandResult<CrmRecord>.Ok(fresh);
    }

    public CommandResult<CrmRecord> UpsertRecord(
        string objectTypeOrAlias,
        string? idOrPropertyValue,
        string? idProperty,
        IReadOnlyDictionary<string, string?> properties,
        ChangeAttribution? attribution = null)
    {
        using var _ = gate.EnterRead();
        lock (_upsertLock)
        {
            var canonicalTypeId = registry.ResolveOrFallback(objectTypeOrAlias);
            CrmRecord? existing = null;

            if (!string.IsNullOrWhiteSpace(idOrPropertyValue))
            {
                existing = !string.IsNullOrWhiteSpace(idProperty) && !string.Equals(idProperty, "hs_object_id", StringComparison.OrdinalIgnoreCase)
                    ? recordStore.FindByProperty(canonicalTypeId, idProperty, idOrPropertyValue)
                    : recordStore.TryGet(canonicalTypeId, idOrPropertyValue);
            }

            if (existing is not null)
            {
                return UpdateRecord(canonicalTypeId, existing.Id, properties, attribution);
            }

            var createProps = new Dictionary<string, string?>(properties, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(idProperty) &&
                !string.Equals(idProperty, "hs_object_id", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(idOrPropertyValue) &&
                !createProps.ContainsKey(idProperty))
            {
                createProps[idProperty] = idOrPropertyValue;
            }

            var createResult = CreateRecord(canonicalTypeId, createProps, attribution: attribution);
            if (!createResult.IsSuccess &&
                createResult.ValidationError?.StatusCode == 409 &&
                !string.IsNullOrWhiteSpace(idProperty) &&
                !string.Equals(idProperty, "hs_object_id", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(idOrPropertyValue))
            {
                var racedExisting = recordStore.FindByProperty(canonicalTypeId, idProperty, idOrPropertyValue);
                if (racedExisting is not null)
                {
                    return UpdateRecord(canonicalTypeId, racedExisting.Id, properties, attribution);
                }
            }

            return createResult;
        }
    }

    public CommandResult<bool> ArchiveRecord(
        string objectTypeOrAlias,
        string recordId,
        ChangeAttribution? attribution = null,
        string? correlationId = null,
        string? causationId = null,
        int depth = 0)
    {
        using var _ = gate.EnterRead();
        var canonicalTypeId = registry.ResolveOrFallback(objectTypeOrAlias);
        var archived = recordStore.Archive(canonicalTypeId, recordId);
        if (!archived)
        {
            return CommandResult<bool>.Missing();
        }

        // Capture associated edges before cleanup so rollup/workflow subscribers know what detached
        var detachedEdges = associationGraph.GetAssociations(canonicalTypeId, recordId);
        associationGraph.DeleteAllForObject(canonicalTypeId, recordId);

        var source = attribution ?? ChangeAttribution.Api;
        var deletedEvent = eventBus.Publish(
            "record.deleted",
            source,
            canonicalTypeId,
            recordId,
            null,
            correlationId,
            causationId,
            depth);

        foreach (var edge in detachedEdges)
        {
            eventBus.Publish(
                "association.deleted",
                source,
                edge.FromObjectTypeId,
                edge.FromObjectId,
                new Dictionary<string, string?>
                {
                    ["toObjectTypeId"] = edge.ToObjectTypeId,
                    ["toObjectId"] = edge.ToObjectId,
                    ["typeId"] = edge.TypeId.ToString(CultureInfo.InvariantCulture)
                },
                deletedEvent.CorrelationId,
                deletedEvent.EventId,
                depth + 1);
        }

        return CommandResult<bool>.Ok(true);
    }

    public CommandResult<CrmRecord> MergeRecords(
        string objectTypeOrAlias,
        string primaryRecordId,
        string secondaryRecordId,
        ChangeAttribution? attribution = null,
        string? correlationId = null,
        string? causationId = null,
        int depth = 0)
    {
        using var _ = gate.EnterRead();
        var canonicalTypeId = registry.ResolveOrFallback(objectTypeOrAlias);
        if (string.Equals(primaryRecordId, secondaryRecordId, StringComparison.Ordinal))
        {
            return CommandResult<CrmRecord>.Invalid(
                WriteValidationResult.InvalidRequest($"Cannot merge record '{primaryRecordId}' with itself."));
        }

        var source = attribution ?? ChangeAttribution.Merge;
        var mergeResult = recordStore.Merge(canonicalTypeId, primaryRecordId, secondaryRecordId, source);
        if (mergeResult is null)
        {
            return CommandResult<CrmRecord>.Missing();
        }

        var displacedEdges = associationGraph.RePointForMerge(canonicalTypeId, secondaryRecordId, primaryRecordId);

        var mergedEvent = eventBus.Publish(
            "record.merged",
            source,
            canonicalTypeId,
            primaryRecordId,
            new Dictionary<string, string?>
            {
                ["mergedObjectId"] = secondaryRecordId
            },
            correlationId,
            causationId,
            depth);

        foreach (var displaced in displacedEdges)
        {
            eventBus.Publish(
                "association.deleted",
                source,
                displaced.FromObjectTypeId,
                displaced.FromObjectId,
                new Dictionary<string, string?>
                {
                    ["toObjectTypeId"] = displaced.ToObjectTypeId,
                    ["toObjectId"] = displaced.ToObjectId,
                    ["typeId"] = displaced.TypeId.ToString(CultureInfo.InvariantCulture)
                },
                mergedEvent.CorrelationId,
                mergedEvent.EventId,
                depth + 1);
        }

        foreach (var change in mergeResult.Changes)
        {
            eventBus.Publish(
                "record.propertyChanged",
                source,
                canonicalTypeId,
                primaryRecordId,
                new Dictionary<string, string?>
                {
                    ["propertyName"] = change.PropertyName,
                    ["oldValue"] = change.OldValue,
                    ["newValue"] = change.NewValue
                },
                mergedEvent.CorrelationId,
                mergedEvent.EventId,
                depth + 1);
        }

        var fresh = recordStore.TryGet(canonicalTypeId, primaryRecordId) ?? mergeResult.Record;
        return CommandResult<CrmRecord>.Ok(fresh);
    }

    public AssociationEdge CreateAssociation(
        string fromObjectType,
        string fromObjectId,
        string toObjectType,
        string toObjectId,
        int typeId,
        string? category = null,
        string? label = null,
        ChangeAttribution? attribution = null,
        string? correlationId = null,
        string? causationId = null,
        int depth = 0)
    {
        using var _ = gate.EnterRead();
        var edge = associationGraph.Create(fromObjectType, fromObjectId, toObjectType, toObjectId, typeId, out var displacedEdges, category, label);
        var source = attribution ?? ChangeAttribution.Api;

        var createdEvent = eventBus.Publish(
            "association.created",
            source,
            edge.FromObjectTypeId,
            edge.FromObjectId,
            new Dictionary<string, string?>
            {
                ["toObjectTypeId"] = edge.ToObjectTypeId,
                ["toObjectId"] = edge.ToObjectId,
                ["typeId"] = edge.TypeId.ToString(CultureInfo.InvariantCulture),
                ["category"] = edge.Category,
                ["label"] = edge.Label
            },
            correlationId,
            causationId,
            depth);

        foreach (var displaced in displacedEdges)
        {
            eventBus.Publish(
                "association.deleted",
                source,
                displaced.FromObjectTypeId,
                displaced.FromObjectId,
                new Dictionary<string, string?>
                {
                    ["toObjectTypeId"] = displaced.ToObjectTypeId,
                    ["toObjectId"] = displaced.ToObjectId,
                    ["typeId"] = displaced.TypeId.ToString(CultureInfo.InvariantCulture)
                },
                createdEvent.CorrelationId,
                createdEvent.EventId,
                depth + 1);
        }

        return edge;
    }

    public bool DeleteAssociation(
        string fromObjectType,
        string fromObjectId,
        string toObjectType,
        string toObjectId,
        int? typeId = null,
        ChangeAttribution? attribution = null,
        string? correlationId = null,
        string? causationId = null,
        int depth = 0)
    {
        using var _ = gate.EnterRead();
        var fromTypeId = registry.ResolveOrFallback(fromObjectType);
        var toTypeId = registry.ResolveOrFallback(toObjectType);
        var deleted = associationGraph.Delete(fromTypeId, fromObjectId, toTypeId, toObjectId, typeId);

        if (deleted)
        {
            var source = attribution ?? ChangeAttribution.Api;
            eventBus.Publish(
                "association.deleted",
                source,
                fromTypeId,
                fromObjectId,
                new Dictionary<string, string?>
                {
                    ["toObjectTypeId"] = toTypeId,
                    ["toObjectId"] = toObjectId,
                    ["typeId"] = typeId?.ToString(CultureInfo.InvariantCulture)
                },
                correlationId,
                causationId,
                depth);
        }

        return deleted;
    }
}
