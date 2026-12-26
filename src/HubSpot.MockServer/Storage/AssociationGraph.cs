using System.Globalization;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Registry;

namespace DamianH.HubSpot.MockServer.Storage;

public sealed record AssociationEdge(
    string FromObjectTypeId,
    string FromObjectId,
    string ToObjectTypeId,
    string ToObjectId,
    int TypeId,
    string Category,
    string? Label,
    bool IsPrimary);

public sealed record AssociationTypeSpec(
    int TypeId,
    string FromObjectTypeId,
    string ToObjectTypeId,
    string Name,
    string Category,
    int? InverseTypeId = null,
    bool IsPrimary = false,
    string? Label = null,
    DateTimeOffset CreatedAt = default,
    DateTimeOffset UpdatedAt = default);

public sealed class AssociationGraph : ISnapshotParticipant
{
    private static readonly HashSet<string> ValidCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "HUBSPOT_DEFINED",
        "USER_DEFINED",
        "INTEGRATOR_DEFINED"
    };

    private readonly Lock _lock = new();
    private readonly ObjectTypeRegistry _registry;
    private readonly TimeProvider _timeProvider;

    // Forward adjacency: (fromTypeId, fromId) -> toTypeId -> list of edges
    private readonly Dictionary<(string TypeId, string RecordId), Dictionary<string, List<AssociationEdge>>> _outgoing = new();
    // Reverse adjacency: (toTypeId, toId) -> fromTypeId -> list of edges
    private readonly Dictionary<(string TypeId, string RecordId), Dictionary<string, List<AssociationEdge>>> _incoming = new();

    private readonly Dictionary<int, AssociationTypeSpec> _standardTypes = new();
    private readonly Dictionary<int, AssociationTypeSpec> _customTypes = new();
    private int _nextCustomTypeId = 1000;

    public AssociationGraph(ObjectTypeRegistry registry, TimeProvider? timeProvider = null)
    {
        _registry = registry;
        _timeProvider = timeProvider ?? TimeProvider.System;
        SeedStandardAssociationTypes();
    }

    public string SnapshotKey => "associations";

    private void SeedStandardAssociationTypes()
    {
        // Standard HubSpot reciprocal association pairs
        AddPair(1, 2, "0-1", "0-2", "contact_to_company", "company_to_contact", isPrimaryFrom: true, isPrimaryTo: false, labelFrom: "Primary", labelTo: "Primary");
        AddPair(279, 280, "0-1", "0-2", "contact_to_company_unlabeled", "company_to_contact_unlabeled");
        AddPair(3, 4, "0-3", "0-1", "deal_to_contact", "contact_to_deal");
        AddPair(5, 6, "0-3", "0-2", "deal_to_company", "company_to_deal", isPrimaryFrom: true, isPrimaryTo: false, labelFrom: "Primary", labelTo: "Primary");
        AddPair(341, 342, "0-3", "0-2", "deal_to_company_unlabeled", "company_to_deal_unlabeled");
        AddPair(15, 16, "0-1", "0-5", "contact_to_ticket", "ticket_to_contact");
        AddPair(25, 26, "0-2", "0-5", "company_to_ticket", "ticket_to_company");
        AddPair(27, 28, "0-3", "0-5", "deal_to_ticket", "ticket_to_deal");
        AddPair(19, 20, "0-3", "0-8", "deal_to_line_item", "line_item_to_deal");
        AddPair(63, 64, "0-14", "0-3", "quote_to_deal", "deal_to_quote");
        AddPair(67, 68, "0-14", "0-8", "quote_to_line_item", "line_item_to_quote");
        AddPair(69, 70, "0-14", "0-1", "quote_to_contact", "contact_to_quote");
        AddPair(71, 72, "0-14", "0-2", "quote_to_company", "company_to_quote");

        // Engagements -> Contacts / Companies / Deals / Tickets
        AddPair(194, 193, "0-48", "0-1", "call_to_contact", "contact_to_call");
        AddPair(182, 181, "0-48", "0-2", "call_to_company", "company_to_call");
        AddPair(206, 205, "0-48", "0-3", "call_to_deal", "deal_to_call");
        AddPair(220, 219, "0-48", "0-5", "call_to_ticket", "ticket_to_call");

        AddPair(198, 197, "0-49", "0-1", "email_to_contact", "contact_to_email");
        AddPair(186, 185, "0-49", "0-2", "email_to_company", "company_to_email");
        AddPair(210, 209, "0-49", "0-3", "email_to_deal", "deal_to_email");
        AddPair(224, 223, "0-49", "0-5", "email_to_ticket", "ticket_to_email");

        AddPair(200, 199, "0-47", "0-1", "meeting_to_contact", "contact_to_meeting");
        AddPair(188, 187, "0-47", "0-2", "meeting_to_company", "company_to_meeting");
        AddPair(212, 211, "0-47", "0-3", "meeting_to_deal", "deal_to_meeting");
        AddPair(226, 225, "0-47", "0-5", "meeting_to_ticket", "ticket_to_meeting");

        AddPair(202, 201, "0-46", "0-1", "note_to_contact", "contact_to_note");
        AddPair(190, 189, "0-46", "0-2", "note_to_company", "company_to_note");
        AddPair(214, 213, "0-46", "0-3", "note_to_deal", "deal_to_note");
        AddPair(228, 227, "0-46", "0-5", "note_to_ticket", "ticket_to_note");

        AddPair(204, 203, "0-27", "0-1", "task_to_contact", "contact_to_task");
        AddPair(192, 191, "0-27", "0-2", "task_to_company", "company_to_task");
        AddPair(216, 215, "0-27", "0-3", "task_to_deal", "deal_to_task");
        AddPair(230, 229, "0-27", "0-5", "task_to_ticket", "ticket_to_task");
    }

    private void AddPair(
        int fromTypeId,
        int toTypeId,
        string fromObjType,
        string toObjType,
        string fromName,
        string toName,
        bool isPrimaryFrom = false,
        bool isPrimaryTo = false,
        string? labelFrom = null,
        string? labelTo = null)
    {
        var now = _timeProvider.GetUtcNow();
        _standardTypes[fromTypeId] = new AssociationTypeSpec(fromTypeId, fromObjType, toObjType, fromName, "HUBSPOT_DEFINED", toTypeId, isPrimaryFrom, labelFrom, now, now);
        _standardTypes[toTypeId] = new AssociationTypeSpec(toTypeId, toObjType, fromObjType, toName, "HUBSPOT_DEFINED", fromTypeId, isPrimaryTo, labelTo, now, now);
    }

    public bool TryValidateAssociationType(
        string fromObjectType,
        string toObjectType,
        int typeId,
        string? category,
        out string? errorMessage)
    {
        lock (_lock)
        {
            var fromTypeId = _registry.ResolveOrFallback(fromObjectType);
            var toTypeId = _registry.ResolveOrFallback(toObjectType);
            return TryValidateAssociationTypeInternal(fromTypeId, toTypeId, typeId, category, out _, out errorMessage);
        }
    }

    private bool TryValidateAssociationTypeInternal(
        string fromTypeId,
        string toTypeId,
        int typeId,
        string? category,
        out AssociationTypeSpec? spec,
        out string? errorMessage)
    {
        spec = null;
        errorMessage = null;

        if (typeId <= 0)
        {
            errorMessage = $"Association type ID must be a positive integer, got {typeId}.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(category) && !ValidCategories.Contains(category))
        {
            errorMessage = $"Invalid association category '{category}'. Expected HUBSPOT_DEFINED, USER_DEFINED, or INTEGRATOR_DEFINED.";
            return false;
        }

        spec = FindTypeSpecInternal(typeId);
        if (spec is null)
        {
            return true;
        }

        if (!string.Equals(spec.FromObjectTypeId, fromTypeId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(spec.ToObjectTypeId, toTypeId, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage =
                $"Association type {typeId} ({spec.Name}) is defined for '{spec.FromObjectTypeId}' -> '{spec.ToObjectTypeId}', " +
                $"not '{fromTypeId}' -> '{toTypeId}'.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(category) &&
            !string.Equals(spec.Category, category, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage =
                $"Association type {typeId} ({spec.Name}) has category '{spec.Category}', not '{category}'.";
            return false;
        }

        return true;
    }

    public AssociationEdge Create(
        string fromObjectType,
        string fromObjectId,
        string toObjectType,
        string toObjectId,
        int typeId,
        string? category = null,
        string? label = null) =>
        Create(fromObjectType, fromObjectId, toObjectType, toObjectId, typeId, out _, category, label);

    public AssociationEdge Create(
        string fromObjectType,
        string fromObjectId,
        string toObjectType,
        string toObjectId,
        int typeId,
        out List<AssociationEdge> displacedEdges,
        string? category = null,
        string? label = null)
    {
        displacedEdges = [];
        lock (_lock)
        {
            var fromTypeId = _registry.ResolveOrFallback(fromObjectType);
            var toTypeId = _registry.ResolveOrFallback(toObjectType);

            if (!TryValidateAssociationTypeInternal(fromTypeId, toTypeId, typeId, category, out var spec, out var errorMessage))
            {
                throw new ArgumentException(errorMessage, nameof(typeId));
            }

            var effectiveCategory = !string.IsNullOrWhiteSpace(category)
                ? category
                : spec?.Category ?? "HUBSPOT_DEFINED";
            var effectiveLabel = label ?? spec?.Label ?? spec?.Name;
            var isPrimary = spec?.IsPrimary ?? false;

            // Enforce single-primary cardinality: replacing an existing primary edge to another target
            if (isPrimary)
            {
                RemoveExistingPrimaryInternal(fromTypeId, fromObjectId, toTypeId, toObjectId, typeId, displacedEdges);
            }

            var edge = new AssociationEdge(
                fromTypeId,
                fromObjectId,
                toTypeId,
                toObjectId,
                typeId,
                effectiveCategory,
                effectiveLabel,
                isPrimary);

            AddEdgeInternal(edge);

            // Maintain reciprocal edge
            var inverseSpec = spec?.InverseTypeId is int invId ? FindTypeSpecInternal(invId) : null;
            var inverseTypeId = inverseSpec?.TypeId ?? typeId;
            var inverseLabel = inverseSpec?.Label ?? inverseSpec?.Name ?? effectiveLabel;
            var inverseIsPrimary = inverseSpec?.IsPrimary ?? false;

            if (inverseIsPrimary)
            {
                RemoveExistingPrimaryInternal(toTypeId, toObjectId, fromTypeId, fromObjectId, inverseTypeId, displacedEdges);
            }

            var reciprocal = new AssociationEdge(
                toTypeId,
                toObjectId,
                fromTypeId,
                fromObjectId,
                inverseTypeId,
                effectiveCategory,
                inverseLabel,
                inverseIsPrimary);

            AddEdgeInternal(reciprocal);

            return edge;
        }
    }

    public AssociationEdge CreateByStringType(
        string fromObjectType,
        string fromObjectId,
        string toObjectType,
        string toObjectId,
        string associationTypeIdOrName,
        string? category = null,
        string? label = null)
    {
        var resolvedTypeId = ResolveTypeId(fromObjectType, toObjectType, associationTypeIdOrName);
        return Create(fromObjectType, fromObjectId, toObjectType, toObjectId, resolvedTypeId, category, label);
    }

    public int ResolveDefaultTypeId(string fromObjectType, string toObjectType)
    {
        lock (_lock)
        {
            var fromTypeId = _registry.ResolveOrFallback(fromObjectType);
            var toTypeId = _registry.ResolveOrFallback(toObjectType);

            var matching = _standardTypes.Values.Concat(_customTypes.Values)
                .Where(t => string.Equals(t.FromObjectTypeId, fromTypeId, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(t.ToObjectTypeId, toTypeId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var unlabeledDefault = matching.FirstOrDefault(t => !t.IsPrimary && string.IsNullOrEmpty(t.Label))
                ?? matching.FirstOrDefault(t => !t.IsPrimary)
                ?? matching.FirstOrDefault();

            if (unlabeledDefault is not null)
            {
                return unlabeledDefault.TypeId;
            }

            // Register a pair-specific unlabeled non-primary association type instead of
            // falling back to contact_to_company (type 1, which enforces single-primary cardinality).
            var now = _timeProvider.GetUtcNow();
            var forwardId = _nextCustomTypeId++;
            if (string.Equals(fromTypeId, toTypeId, StringComparison.OrdinalIgnoreCase))
            {
                _customTypes[forwardId] = new AssociationTypeSpec(
                    forwardId,
                    fromTypeId,
                    toTypeId,
                    $"{fromTypeId}_to_{toTypeId}",
                    "USER_DEFINED",
                    forwardId,
                    IsPrimary: false,
                    Label: null,
                    CreatedAt: now,
                    UpdatedAt: now);
            }
            else
            {
                var inverseId = _nextCustomTypeId++;
                _customTypes[forwardId] = new AssociationTypeSpec(
                    forwardId,
                    fromTypeId,
                    toTypeId,
                    $"{fromTypeId}_to_{toTypeId}",
                    "USER_DEFINED",
                    inverseId,
                    IsPrimary: false,
                    Label: null,
                    CreatedAt: now,
                    UpdatedAt: now);
                _customTypes[inverseId] = new AssociationTypeSpec(
                    inverseId,
                    toTypeId,
                    fromTypeId,
                    $"{toTypeId}_to_{fromTypeId}",
                    "USER_DEFINED",
                    forwardId,
                    IsPrimary: false,
                    Label: null,
                    CreatedAt: now,
                    UpdatedAt: now);
            }

            return forwardId;
        }
    }

    public int ResolveTypeId(string fromObjectType, string toObjectType, string associationTypeIdOrName)
    {
        if (string.IsNullOrWhiteSpace(associationTypeIdOrName))
        {
            return ResolveDefaultTypeId(fromObjectType, toObjectType);
        }

        if (int.TryParse(associationTypeIdOrName, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        lock (_lock)
        {
            var fromTypeId = _registry.ResolveOrFallback(fromObjectType);
            var toTypeId = _registry.ResolveOrFallback(toObjectType);

            var byName = _standardTypes.Values.Concat(_customTypes.Values)
                .FirstOrDefault(t =>
                    string.Equals(t.FromObjectTypeId, fromTypeId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(t.ToObjectTypeId, toTypeId, StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(t.Name, associationTypeIdOrName, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(t.Label, associationTypeIdOrName, StringComparison.OrdinalIgnoreCase)));
            if (byName is not null)
            {
                return byName.TypeId;
            }

            var mismatchedByName = _standardTypes.Values.Concat(_customTypes.Values)
                .FirstOrDefault(t => string.Equals(t.Name, associationTypeIdOrName, StringComparison.OrdinalIgnoreCase));
            if (mismatchedByName is not null)
            {
                return mismatchedByName.TypeId;
            }

            return ResolveDefaultTypeId(fromTypeId, toTypeId);
        }
    }

    public string? ResolveTargetObjectTypeId(string fromObjectType, int associationTypeId)
    {
        lock (_lock)
        {
            var fromTypeId = _registry.ResolveOrFallback(fromObjectType);
            var spec = FindTypeSpecInternal(associationTypeId);
            if (spec is null)
            {
                return null;
            }

            if (string.Equals(spec.FromObjectTypeId, fromTypeId, StringComparison.OrdinalIgnoreCase))
            {
                return spec.ToObjectTypeId;
            }

            return null;
        }
    }

    public IReadOnlyList<AssociationEdge> GetAssociations(string fromObjectType, string fromObjectId, string? toObjectType = null)
    {
        lock (_lock)
        {
            var fromTypeId = _registry.ResolveOrFallback(fromObjectType);
            if (!_outgoing.TryGetValue((fromTypeId, fromObjectId), out var byTarget))
            {
                return [];
            }

            if (string.IsNullOrWhiteSpace(toObjectType))
            {
                return byTarget.Values.SelectMany(l => l).ToList();
            }

            var toTypeId = _registry.ResolveOrFallback(toObjectType);
            return byTarget.TryGetValue(toTypeId, out var edges) ? edges.ToList() : [];
        }
    }

    public Dictionary<string, IReadOnlyList<AssociationEdge>> GetAssociationsBatch(
        IEnumerable<string> fromObjectIds,
        string fromObjectType,
        string toObjectType)
    {
        var result = new Dictionary<string, IReadOnlyList<AssociationEdge>>(StringComparer.Ordinal);
        foreach (var id in fromObjectIds)
        {
            result[id] = GetAssociations(fromObjectType, id, toObjectType);
        }

        return result;
    }

    public bool Delete(
        string fromObjectType,
        string fromObjectId,
        string toObjectType,
        string toObjectId,
        int? typeId = null)
    {
        lock (_lock)
        {
            var fromTypeId = _registry.ResolveOrFallback(fromObjectType);
            var toTypeId = _registry.ResolveOrFallback(toObjectType);

            var removedForward = RemoveEdgeInternal(fromTypeId, fromObjectId, toTypeId, toObjectId, typeId);

            int? inverseTypeId = null;
            if (typeId.HasValue)
            {
                var spec = FindTypeSpecInternal(typeId.Value);
                inverseTypeId = spec?.InverseTypeId ?? typeId.Value;
            }

            var removedReverse = RemoveEdgeInternal(toTypeId, toObjectId, fromTypeId, fromObjectId, inverseTypeId);
            return removedForward || removedReverse;
        }
    }

    public void DeleteAllForObject(string objectType, string objectId)
    {
        lock (_lock)
        {
            var canonicalType = _registry.ResolveOrFallback(objectType);
            var key = (canonicalType, objectId);

            if (_outgoing.Remove(key, out var outgoingTargets))
            {
                foreach (var (toType, edges) in outgoingTargets)
                {
                    foreach (var edge in edges)
                    {
                        RemoveSingleDirectionInternal(_outgoing, (toType, edge.ToObjectId), canonicalType, objectId, null);
                        RemoveSingleDirectionInternal(_incoming, (toType, edge.ToObjectId), canonicalType, objectId, null);
                    }
                }
            }

            if (_incoming.Remove(key, out var incomingSources))
            {
                foreach (var (fromType, edges) in incomingSources)
                {
                    foreach (var edge in edges)
                    {
                        RemoveSingleDirectionInternal(_outgoing, (fromType, edge.FromObjectId), canonicalType, objectId, null);
                        RemoveSingleDirectionInternal(_incoming, (fromType, edge.FromObjectId), canonicalType, objectId, null);
                    }
                }
            }
        }
    }

    public IReadOnlyList<AssociationEdge> RePointForMerge(string objectType, string secondaryId, string primaryId)
    {
        var displacedEdges = new List<AssociationEdge>();
        lock (_lock)
        {
            var canonicalType = _registry.ResolveOrFallback(objectType);
            var existingOutgoing = GetAssociations(canonicalType, secondaryId);
            DeleteAllForObject(canonicalType, secondaryId);

            foreach (var edge in existingOutgoing)
            {
                // Avoid self-loop if secondary was associated with primary
                if (string.Equals(edge.ToObjectTypeId, canonicalType, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(edge.ToObjectId, primaryId, StringComparison.Ordinal))
                {
                    continue;
                }

                Create(canonicalType, primaryId, edge.ToObjectTypeId, edge.ToObjectId, edge.TypeId, out var displaced, edge.Category, edge.Label);
                if (displaced.Count > 0)
                {
                    displacedEdges.AddRange(displaced);
                }
            }
        }

        return displacedEdges;
    }

    public Dictionary<string, object>? FormatAssociationsForQuery(
        string objectType,
        string objectId,
        IEnumerable<string>? requestedAssociationTypes)
    {
        if (requestedAssociationTypes is null)
        {
            return null;
        }

        var requested = requestedAssociationTypes
            .SelectMany(s => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (requested.Count == 0)
        {
            return null;
        }

        var map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var targetAlias in requested)
        {
            var edges = GetAssociations(objectType, objectId, targetAlias);
            if (edges.Count == 0)
            {
                continue;
            }

            var targetDef = _registry.GetObjectType(targetAlias);
            var bucketKey = targetDef?.Name ?? targetAlias;
            map[bucketKey] = new
            {
                results = edges.Select(e => new
                {
                    id = e.ToObjectId,
                    type = FindTypeSpecInternal(e.TypeId)?.Name ?? e.Label ?? e.TypeId.ToString(CultureInfo.InvariantCulture)
                }).ToArray()
            };
        }

        return map.Count > 0 ? map : null;
    }

    // --- Association Type Definitions ---

    public AssociationTypeSpec? GetAssociationType(int typeId)
    {
        lock (_lock)
        {
            return FindTypeSpecInternal(typeId);
        }
    }

    public IReadOnlyList<AssociationTypeSpec> GetAssociationTypes(string fromObjectType, string toObjectType)
    {
        lock (_lock)
        {
            var fromId = _registry.ResolveOrFallback(fromObjectType);
            var toId = _registry.ResolveOrFallback(toObjectType);

            var matching = _standardTypes.Values
                .Concat(_customTypes.Values)
                .Where(t => string.Equals(t.FromObjectTypeId, fromId, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(t.ToObjectTypeId, toId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            return matching;
        }
    }

    public IReadOnlyList<AssociationTypeSpec> GetAssociationTypesForObject(string objectType, bool includeStandard = true)
    {
        lock (_lock)
        {
            var canonicalId = _registry.ResolveOrFallback(objectType);
            var source = includeStandard
                ? _standardTypes.Values.Concat(_customTypes.Values)
                : _customTypes.Values.AsEnumerable();

            return source
                .Where(t => string.Equals(t.FromObjectTypeId, canonicalId, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(t.ToObjectTypeId, canonicalId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(t => t.TypeId)
                .ToList();
        }
    }

    public AssociationTypeSpec CreateCustomAssociationType(
        string fromObjectType,
        string toObjectType,
        string name,
        string? label = null,
        string category = "USER_DEFINED")
    {
        lock (_lock)
        {
            var fromId = _registry.ResolveOrFallback(fromObjectType);
            var toId = _registry.ResolveOrFallback(toObjectType);
            var now = _timeProvider.GetUtcNow();

            var forwardId = _nextCustomTypeId++;
            var inverseId = _nextCustomTypeId++;

            var forward = new AssociationTypeSpec(forwardId, fromId, toId, name, category, inverseId, false, label ?? name, now, now);
            var inverse = new AssociationTypeSpec(inverseId, toId, fromId, $"{name}_inverse", category, forwardId, false, label ?? name, now, now);

            _customTypes[forwardId] = forward;
            _customTypes[inverseId] = inverse;
            return forward;
        }
    }

    public AssociationTypeSpec? UpdateCustomAssociationType(int typeId, string? label)
    {
        lock (_lock)
        {
            if (_customTypes.TryGetValue(typeId, out var existing))
            {
                var now = _timeProvider.GetUtcNow();
                var effectiveLabel = label ?? existing.Label;
                var updated = existing with { Label = effectiveLabel, Name = label ?? existing.Name, UpdatedAt = now };
                _customTypes[typeId] = updated;

                var affectedTypeIds = new HashSet<int> { typeId };
                if (existing.InverseTypeId is int invId && _customTypes.TryGetValue(invId, out var invExisting))
                {
                    _customTypes[invId] = invExisting with { Label = effectiveLabel, UpdatedAt = now };
                    affectedTypeIds.Add(invId);
                }

                UpdateEdgeLabelsInternal(_outgoing, affectedTypeIds, effectiveLabel);
                UpdateEdgeLabelsInternal(_incoming, affectedTypeIds, effectiveLabel);
                return updated;
            }

            return _standardTypes.GetValueOrDefault(typeId);
        }
    }

    private static void UpdateEdgeLabelsInternal(
        Dictionary<(string TypeId, string RecordId), Dictionary<string, List<AssociationEdge>>> index,
        HashSet<int> typeIds,
        string? label)
    {
        foreach (var byTarget in index.Values)
        {
            foreach (var edges in byTarget.Values)
            {
                for (var i = 0; i < edges.Count; i++)
                {
                    if (typeIds.Contains(edges[i].TypeId))
                    {
                        edges[i] = edges[i] with { Label = label };
                    }
                }
            }
        }
    }

    public bool DeleteCustomAssociationType(int typeId)
    {
        lock (_lock)
        {
            if (_standardTypes.ContainsKey(typeId))
            {
                return false;
            }

            if (_customTypes.Remove(typeId, out var removed))
            {
                if (removed.InverseTypeId is int invId)
                {
                    _customTypes.Remove(invId);
                }

                return true;
            }

            return false;
        }
    }

    public bool DeleteCustomAssociationTypeForObject(string objectType, int typeId)
    {
        lock (_lock)
        {
            if (_standardTypes.ContainsKey(typeId))
            {
                return false;
            }

            var canonicalId = _registry.ResolveOrFallback(objectType);
            if (!_customTypes.TryGetValue(typeId, out var existing))
            {
                return false;
            }

            if (!string.Equals(existing.FromObjectTypeId, canonicalId, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(existing.ToObjectTypeId, canonicalId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _customTypes.Remove(typeId);
            if (existing.InverseTypeId is int invId)
            {
                _customTypes.Remove(invId);
            }

            return true;
        }
    }

    public int CountAllDirectedEdges()
    {
        lock (_lock)
        {
            return _outgoing.Values.Sum(dict => dict.Values.Sum(list => list.Count));
        }
    }

    private AssociationTypeSpec? FindTypeSpecInternal(int typeId) =>
        _standardTypes.TryGetValue(typeId, out var std)
            ? std
            : _customTypes.GetValueOrDefault(typeId);

    private void RemoveExistingPrimaryInternal(
        string fromTypeId,
        string fromObjectId,
        string toTypeId,
        string newPrimaryToId,
        int primaryTypeId,
        List<AssociationEdge> displaced)
    {
        if (!_outgoing.TryGetValue((fromTypeId, fromObjectId), out var byTarget) ||
            !byTarget.TryGetValue(toTypeId, out var edges))
        {
            return;
        }

        var oldPrimaries = edges
            .Where(e => e.IsPrimary && !string.Equals(e.ToObjectId, newPrimaryToId, StringComparison.Ordinal))
            .ToList();

        foreach (var old in oldPrimaries)
        {
            RemoveEdgeInternal(fromTypeId, fromObjectId, toTypeId, old.ToObjectId, old.TypeId);
            var invId = FindTypeSpecInternal(old.TypeId)?.InverseTypeId ?? primaryTypeId;
            RemoveEdgeInternal(toTypeId, old.ToObjectId, fromTypeId, fromObjectId, invId);
            displaced.Add(old);
        }
    }

    private void AddEdgeInternal(AssociationEdge edge)
    {
        var outKey = (edge.FromObjectTypeId, edge.FromObjectId);
        if (!_outgoing.TryGetValue(outKey, out var outTargets))
        {
            outTargets = new Dictionary<string, List<AssociationEdge>>(StringComparer.OrdinalIgnoreCase);
            _outgoing[outKey] = outTargets;
        }

        if (!outTargets.TryGetValue(edge.ToObjectTypeId, out var outList))
        {
            outList = [];
            outTargets[edge.ToObjectTypeId] = outList;
        }

        outList.RemoveAll(e =>
            string.Equals(e.ToObjectId, edge.ToObjectId, StringComparison.Ordinal) &&
            e.TypeId == edge.TypeId);
        outList.Add(edge);

        var inKey = (edge.ToObjectTypeId, edge.ToObjectId);
        if (!_incoming.TryGetValue(inKey, out var inSources))
        {
            inSources = new Dictionary<string, List<AssociationEdge>>(StringComparer.OrdinalIgnoreCase);
            _incoming[inKey] = inSources;
        }

        if (!inSources.TryGetValue(edge.FromObjectTypeId, out var inList))
        {
            inList = [];
            inSources[edge.FromObjectTypeId] = inList;
        }

        inList.RemoveAll(e =>
            string.Equals(e.FromObjectId, edge.FromObjectId, StringComparison.Ordinal) &&
            e.TypeId == edge.TypeId);
        inList.Add(edge);
    }

    private bool RemoveEdgeInternal(string fromTypeId, string fromObjectId, string toTypeId, string toObjectId, int? typeId)
    {
        var r1 = RemoveSingleDirectionInternal(_outgoing, (fromTypeId, fromObjectId), toTypeId, toObjectId, typeId, matchToId: true);
        RemoveSingleDirectionInternal(_incoming, (toTypeId, toObjectId), fromTypeId, fromObjectId, typeId, matchToId: false);
        return r1;
    }

    private static bool RemoveSingleDirectionInternal(
        Dictionary<(string TypeId, string RecordId), Dictionary<string, List<AssociationEdge>>> index,
        (string TypeId, string RecordId) key,
        string otherTypeId,
        string otherRecordId,
        int? typeId,
        bool matchToId = true)
    {
        if (!index.TryGetValue(key, out var map) || !map.TryGetValue(otherTypeId, out var list))
        {
            return false;
        }

        var removed = list.RemoveAll(e =>
            string.Equals(matchToId ? e.ToObjectId : e.FromObjectId, otherRecordId, StringComparison.Ordinal) &&
            (!typeId.HasValue || e.TypeId == typeId.Value));

        return removed > 0;
    }

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            var snapshot = new AssociationSnapshotData
            {
                NextCustomTypeId = _nextCustomTypeId,
                CustomTypes = _customTypes.Values.ToList(),
                Edges = _outgoing.Values.SelectMany(d => d.Values).SelectMany(l => l).ToList()
            };
            return JsonSerializer.SerializeToElement(snapshot);
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        var data = JsonSerializer.Deserialize<AssociationSnapshotData>(state.GetRawText());
        if (data is null)
        {
            return;
        }

        lock (_lock)
        {
            _outgoing.Clear();
            _incoming.Clear();
            _customTypes.Clear();
            _nextCustomTypeId = data.NextCustomTypeId;

            foreach (var ct in data.CustomTypes)
            {
                _customTypes[ct.TypeId] = ct;
                if (ct.TypeId >= _nextCustomTypeId)
                {
                    _nextCustomTypeId = ct.TypeId + 1;
                }
            }

            foreach (var edge in data.Edges)
            {
                AddEdgeInternal(edge);
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _outgoing.Clear();
            _incoming.Clear();
            _customTypes.Clear();
            _nextCustomTypeId = 1000;
        }
    }

    private sealed class AssociationSnapshotData
    {
        public int NextCustomTypeId { get; set; } = 1000;
        public List<AssociationTypeSpec> CustomTypes { get; set; } = [];
        public List<AssociationEdge> Edges { get; set; } = [];
    }
}
