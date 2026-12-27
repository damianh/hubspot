using System.Text.Json;
using DamianH.HubSpot.MockServer.Apis.Models;
using DamianH.HubSpot.MockServer.Commands;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Storage;
using Microsoft.AspNetCore.Http;

namespace DamianH.HubSpot.MockServer.Routes;

internal static class CrmRouteHelpers
{
    public static IResult ToErrorResult(WriteValidationResult validation)
    {
        var payload = new
        {
            status = "error",
            message = validation.Message ?? "Property values were not valid",
            correlationId = Guid.NewGuid().ToString(),
            category = validation.Category ?? "VALIDATION_ERROR",
            errors = validation.Errors.Select(e => new
            {
                isValid = false,
                message = e.Message,
                error = e.Error,
                name = e.Name,
                localizedErrorMessage = e.LocalizedErrorMessage,
                context = new { propertyName = new[] { e.Name } }
            }).ToArray()
        };

        return Results.Json(payload, statusCode: validation.StatusCode);
    }

    public static IReadOnlyDictionary<string, string?> ToNullableDictionary(IDictionary<string, string>? props)
    {
        var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (props is null) return dict;

        foreach (var (k, v) in props)
        {
            dict[k] = v;
        }

        return dict;
    }

    public static IReadOnlyList<InlineAssociationInput> ParseInlineAssociations(IEnumerable<Association>? associations)
    {
        if (associations is null) return [];

        var list = new List<InlineAssociationInput>();
        foreach (var assoc in associations)
        {
            if (assoc?.To?.Id is null || assoc.Types is null) continue;
            foreach (var type in assoc.Types)
            {
                list.Add(new InlineAssociationInput(assoc.To.Id, type.AssociationTypeId, type.AssociationCategory));
            }
        }

        return list;
    }

    public static SimplePublicObject ToSimplePublicObject(
        CrmRecord record,
        AssociationGraph associationGraph,
        IEnumerable<string>? requestedProperties = null,
        IEnumerable<string>? propertiesWithHistory = null,
        IEnumerable<string>? requestedAssociations = null)
    {
        var normalizedProps = SplitCommaSeparated(requestedProperties);
        var normalizedHistory = SplitCommaSeparated(propertiesWithHistory);

        Dictionary<string, List<ValueWithTimestamp>>? historyMap = null;
        if (normalizedHistory.Count > 0)
        {
            historyMap = new Dictionary<string, List<ValueWithTimestamp>>(StringComparer.OrdinalIgnoreCase);
            foreach (var propName in normalizedHistory)
            {
                if (record.PropertyHistory.TryGetValue(propName, out var entries))
                {
                    historyMap[propName] = entries
                        .AsEnumerable()
                        .Reverse()
                        .Select(e => new ValueWithTimestamp
                        {
                            Value = e.Value,
                            Timestamp = e.Timestamp,
                            SourceType = e.SourceType,
                            SourceId = e.SourceId,
                            SourceLabel = e.SourceLabel,
                            UpdatedByUserId = e.UpdatedByUserId
                        })
                        .ToList();
                }
            }
        }

        return new SimplePublicObject
        {
            Id = record.Id,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            Archived = record.Archived,
            ArchivedAt = record.ArchivedAt,
            Properties = record.ProjectProperties(normalizedProps.Count > 0 ? normalizedProps : null),
            PropertiesWithHistory = historyMap,
            Associations = associationGraph.FormatAssociationsForQuery(record.ObjectTypeId, record.Id, requestedAssociations)
        };
    }

    public static SimplePublicObjectWithAssociations ToSimplePublicObjectWithAssociations(
        CrmRecord record,
        AssociationGraph associationGraph,
        IEnumerable<string>? requestedProperties = null,
        IEnumerable<string>? requestedAssociations = null)
    {
        var normalizedProps = SplitCommaSeparated(requestedProperties);
        return new SimplePublicObjectWithAssociations
        {
            Id = record.Id,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            Archived = record.Archived,
            Properties = record.ProjectProperties(normalizedProps.Count > 0 ? normalizedProps : null),
            Associations = associationGraph.FormatAssociationsForQuery(record.ObjectTypeId, record.Id, requestedAssociations)
                ?? new Dictionary<string, object>()
        };
    }

    public static SearchQuerySpec ToSearchQuerySpec(PublicObjectSearchRequest request)
    {
        var groups = request.FilterGroups?.Select(g =>
            new QueryFilterGroup(
                (g.Filters ?? []).Select(f =>
                    new QueryFilter(
                        f.PropertyName,
                        f.Operator ?? "EQ",
                        f.Value,
                        f.HighValue,
                        f.Values)).ToList()))
            .ToList();

        List<QuerySort>? sorts = null;
        if (request.Sorts is { Count: > 0 })
        {
            sorts = [];
            foreach (var sortEl in request.Sorts)
            {
                if (sortEl.ValueKind == JsonValueKind.String)
                {
                    var raw = sortEl.GetString();
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        var desc = raw.StartsWith('-');
                        var prop = desc ? raw[1..] : raw;
                        sorts.Add(new QuerySort(prop, desc));
                    }
                }
                else if (sortEl.ValueKind == JsonValueKind.Object)
                {
                    var propName = sortEl.TryGetProperty("propertyName", out var p) ? p.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(propName))
                    {
                        var dir = sortEl.TryGetProperty("direction", out var d) ? d.GetString()
                            : sortEl.TryGetProperty("order", out var o) ? o.GetString()
                            : null;
                        var desc = string.Equals(dir, "DESCENDING", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(dir, "DESC", StringComparison.OrdinalIgnoreCase);
                        sorts.Add(new QuerySort(propName, desc));
                    }
                }
            }
        }

        return new SearchQuerySpec(
            groups,
            request.Query,
            sorts,
            request.Limit ?? 10,
            request.After);
    }

    public static List<string> SplitCommaSeparated(IEnumerable<string>? values)
    {
        if (values is null) return [];
        return values
            .SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
