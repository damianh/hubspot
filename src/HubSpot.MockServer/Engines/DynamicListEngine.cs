using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Events;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Repositories.List;
using DamianH.HubSpot.MockServer.Storage;

namespace DamianH.HubSpot.MockServer.Engines;

internal sealed class DynamicListEngine(
    ListRepository listRepository,
    CrmRecordStore records,
    ObjectTypeRegistry registry,
    FilterCompiler filterCompiler,
    DomainEventBus eventBus) : IDomainEventSubscriber
{
    private readonly Lock _reconcileLock = new();

    public int Order => 20;

    public void OnEvent(DomainEvent domainEvent, EventDispatchContext context)
    {
        if (string.IsNullOrEmpty(domainEvent.ObjectTypeId) || string.IsNullOrEmpty(domainEvent.RecordId))
        {
            return;
        }

        if (domainEvent.EventType is not ("record.created" or "record.propertyChanged" or "record.deleted" or "record.merged"))
        {
            return;
        }

        string? mergedSecondaryId = null;
        if (domainEvent.EventType == "record.merged" &&
            domainEvent.Data is not null &&
            domainEvent.Data.TryGetValue("mergedObjectId", out var secondary) &&
            !string.IsNullOrWhiteSpace(secondary))
        {
            mergedSecondaryId = secondary;
        }

        List<(string EventType, string RecordId, string ListId, string? ListName)>? pendingEvents = null;

        lock (_reconcileLock)
        {
            var dynamicLists = listRepository
                .GetAllLists()
                .Where(l => string.Equals(l.ProcessingType, "DYNAMIC", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(registry.ResolveOrFallback(l.ObjectTypeId ?? "0-1"), domainEvent.ObjectTypeId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (dynamicLists.Count == 0) return;

            var record = domainEvent.EventType == "record.deleted"
                ? null
                : records.TryGet(domainEvent.ObjectTypeId, domainEvent.RecordId);

            foreach (var list in dynamicLists)
            {
                if (list.Id is null) continue;

                var predicate = BuildPredicate(list);
                var shouldBeMember = record is not null && predicate(record);
                var currentMembers = listRepository.GetMemberships(list.Id).ToHashSet(StringComparer.Ordinal);
                var isMember = currentMembers.Contains(domainEvent.RecordId);

                if (mergedSecondaryId is not null && currentMembers.Contains(mergedSecondaryId))
                {
                    listRepository.RemoveMemberships(list.Id, [mergedSecondaryId]);
                    (pendingEvents ??= []).Add(("list.membership.removed", mergedSecondaryId, list.Id, list.Name));
                }

                if (shouldBeMember && !isMember)
                {
                    listRepository.AddMemberships(list.Id, [domainEvent.RecordId]);
                    (pendingEvents ??= []).Add(("list.membership.added", domainEvent.RecordId, list.Id, list.Name));
                }
                else if (!shouldBeMember && isMember)
                {
                    listRepository.RemoveMemberships(list.Id, [domainEvent.RecordId]);
                    (pendingEvents ??= []).Add(("list.membership.removed", domainEvent.RecordId, list.Id, list.Name));
                }
            }
        }

        if (pendingEvents is not null)
        {
            foreach (var (eventType, recordId, listId, listName) in pendingEvents)
            {
                eventBus.Publish(
                    eventType,
                    ChangeAttribution.Workflow,
                    domainEvent.ObjectTypeId,
                    recordId,
                    new Dictionary<string, string?> { ["listId"] = listId, ["listName"] = listName },
                    correlationId: context.CorrelationId,
                    causationId: domainEvent.EventId,
                    depth: domainEvent.Depth + 1);
            }
        }
    }

    public void EvaluateList(string listId)
    {
        lock (_reconcileLock)
        {
            var list = listRepository.GetList(listId);
            if (list is null || !string.Equals(list.ProcessingType, "DYNAMIC", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var objectTypeId = registry.ResolveOrFallback(list.ObjectTypeId ?? "0-1");
            var predicate = BuildPredicate(list);

            var matchingIds = records
                .GetAll(objectTypeId)
                .Where(predicate)
                .Select(r => r.Id)
                .ToHashSet(StringComparer.Ordinal);

            var existingIds = listRepository.GetMemberships(listId).ToHashSet(StringComparer.Ordinal);
            var toAdd = matchingIds.Except(existingIds).ToList();
            var toRemove = existingIds.Except(matchingIds).ToList();

            if (toAdd.Count > 0)
            {
                listRepository.AddMemberships(listId, toAdd);
            }

            if (toRemove.Count > 0)
            {
                listRepository.RemoveMemberships(listId, toRemove);
            }
        }
    }

    public void EvaluateAllDynamicLists()
    {
        foreach (var list in listRepository.GetAllLists())
        {
            if (list.Id is not null && string.Equals(list.ProcessingType, "DYNAMIC", StringComparison.OrdinalIgnoreCase))
            {
                EvaluateList(list.Id);
            }
        }
    }

    public void ValidateFilterBranch(ListDefinition list)
    {
        if (list.FilterBranch is null)
        {
            return;
        }

        _ = BuildPredicate(list);
    }

    private Func<CrmRecord, bool> BuildPredicate(ListDefinition list)
    {
        var filterBranch = list.FilterBranch;
        if (filterBranch is null)
        {
            return _ => false;
        }

        var objectTypeId = registry.ResolveOrFallback(list.ObjectTypeId ?? "0-1");
        JsonElement root;
        if (filterBranch is JsonElement je)
        {
            root = je;
        }
        else
        {
            root = JsonSerializer.SerializeToElement(filterBranch);
        }

        if (root.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return _ => false;
        }

        // Format A: { filterGroups: [ { filters: [ ... ] } ] }
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("filterGroups", out var fgEl) && fgEl.ValueKind == JsonValueKind.Array)
        {
            var groups = ParseFilterGroups(fgEl);
            return filterCompiler.CompilePredicate(objectTypeId, groups);
        }

        // Format B: HubSpot v3 Lists recursive filterBranch tree
        return CompileFilterBranchNode(objectTypeId, root);
    }

    private Func<CrmRecord, bool> CompileFilterBranchNode(string objectTypeId, JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return _ => true;
        }

        var branchType = node.TryGetProperty("filterBranchType", out var bt)
            ? bt.GetString()?.ToUpperInvariant() ?? "AND"
            : "AND";
        var operatorMode = node.TryGetProperty("filterBranchOperator", out var bo)
            ? bo.GetString()?.ToUpperInvariant() ?? branchType
            : branchType;

        var predicates = new List<Func<CrmRecord, bool>>();

        if (node.TryGetProperty("filters", out var filtersEl) && filtersEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in filtersEl.EnumerateArray())
            {
                var qf = ParseSingleFilter(f);
                if (qf is not null)
                {
                    predicates.Add(filterCompiler.CompilePredicate(objectTypeId, [new QueryFilterGroup([qf])]));
                }
            }
        }

        if (node.TryGetProperty("filterBranches", out var subBranchesEl) && subBranchesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var sub in subBranchesEl.EnumerateArray())
            {
                predicates.Add(CompileFilterBranchNode(objectTypeId, sub));
            }
        }

        if (predicates.Count == 0)
        {
            return _ => true;
        }

        var isOr = operatorMode is "OR";
        return record => isOr
            ? predicates.Any(p => p(record))
            : predicates.All(p => p(record));
    }

    public static List<QueryFilterGroup> ParseFilterGroups(JsonElement filterGroupsArray)
    {
        var groups = new List<QueryFilterGroup>();
        foreach (var g in filterGroupsArray.EnumerateArray())
        {
            var filters = new List<QueryFilter>();
            if (g.TryGetProperty("filters", out var filtersEl) && filtersEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in filtersEl.EnumerateArray())
                {
                    var qf = ParseSingleFilter(f);
                    if (qf is not null) filters.Add(qf);
                }
            }
            groups.Add(new QueryFilterGroup(filters));
        }
        return groups;
    }

    private static QueryFilter? ParseSingleFilter(JsonElement f)
    {
        if (f.ValueKind != JsonValueKind.Object) return null;

        // Standard search filter shape: { propertyName, operator, value, highValue, values }
        if (f.TryGetProperty("propertyName", out var pn))
        {
            var prop = pn.GetString();
            var op = f.TryGetProperty("operator", out var opEl) ? opEl.GetString() ?? "EQ" : "EQ";
            var val = f.TryGetProperty("value", out var vEl) && vEl.ValueKind != JsonValueKind.Null ? vEl.ToString() : null;
            var high = f.TryGetProperty("highValue", out var hEl) && hEl.ValueKind != JsonValueKind.Null ? hEl.ToString() : null;
            List<string>? vals = null;
            if (f.TryGetProperty("values", out var vsEl) && vsEl.ValueKind == JsonValueKind.Array)
            {
                vals = vsEl.EnumerateArray().Select(x => x.ToString()).ToList();
            }
            return string.IsNullOrEmpty(prop) ? null : new QueryFilter(prop, NormalizeListOperator(op), val, high, vals);
        }

        // HubSpot Lists v3 filter shape: { property, operation: { operator, value, values, lowerBound, upperBound } }
        if (f.TryGetProperty("property", out var pEl))
        {
            var prop = pEl.GetString();
            if (string.IsNullOrEmpty(prop)) return null;

            if (f.TryGetProperty("operation", out var opObj) && opObj.ValueKind == JsonValueKind.Object)
            {
                var op = opObj.TryGetProperty("operator", out var opName) ? opName.GetString() ?? "IS_EQUAL_TO" : "IS_EQUAL_TO";
                var val = opObj.TryGetProperty("value", out var vEl) && vEl.ValueKind != JsonValueKind.Null
                    ? vEl.ToString()
                    : opObj.TryGetProperty("lowerBound", out var lbEl) ? lbEl.ToString() : null;
                var high = opObj.TryGetProperty("upperBound", out var ubEl) && ubEl.ValueKind != JsonValueKind.Null ? ubEl.ToString() : null;
                List<string>? vals = null;
                if (opObj.TryGetProperty("values", out var vsEl) && vsEl.ValueKind == JsonValueKind.Array)
                {
                    vals = vsEl.EnumerateArray().Select(x => x.ToString()).ToList();
                }

                return new QueryFilter(prop, NormalizeListOperator(op), val, high, vals);
            }
        }

        return null;
    }

    private static string NormalizeListOperator(string op) => op.ToUpperInvariant() switch
    {
        "IS_EQUAL_TO" or "EQ" or "EQUALS" => "EQ",
        "IS_NOT_EQUAL_TO" or "NEQ" => "NEQ",
        "IS_GREATER_THAN" or "GT" => "GT",
        "IS_GREATER_THAN_OR_EQUAL_TO" or "GTE" => "GTE",
        "IS_LESS_THAN" or "LT" => "LT",
        "IS_LESS_THAN_OR_EQUAL_TO" or "LTE" => "LTE",
        "IS_BETWEEN" or "BETWEEN" => "BETWEEN",
        "IS_ANY_OF" or "IN" => "IN",
        "IS_NONE_OF" or "NOT_IN" => "NOT_IN",
        "IS_KNOWN" or "HAS_PROPERTY" => "HAS_PROPERTY",
        "IS_UNKNOWN" or "NOT_HAS_PROPERTY" => "NOT_HAS_PROPERTY",
        "CONTAINS" or "CONTAINS_TOKEN" => "CONTAINS_TOKEN",
        "DOES_NOT_CONTAIN" or "NOT_CONTAINS_TOKEN" => "NOT_CONTAINS_TOKEN",
        _ => op.ToUpperInvariant()
    };
}
