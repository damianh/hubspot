using System.Globalization;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Storage;

namespace DamianH.HubSpot.MockServer.Query;

public sealed record QueryFilter(
    string PropertyName,
    string Operator,
    string? Value = null,
    string? HighValue = null,
    IReadOnlyList<string>? Values = null);

public sealed record QueryFilterGroup(IReadOnlyList<QueryFilter> Filters);

public sealed record QuerySort(string PropertyName, bool Descending = false);

public sealed record SearchQuerySpec(
    IReadOnlyList<QueryFilterGroup>? FilterGroups = null,
    string? Query = null,
    IReadOnlyList<QuerySort>? Sorts = null,
    int Limit = 10,
    string? After = null);

public sealed record SearchExecutionResult(
    IReadOnlyList<CrmRecord> Results,
    int Total,
    string? NextAfter);

public sealed class FilterValidationException : ArgumentException
{
    public FilterValidationException()
    {
    }

    public FilterValidationException(string message)
        : base(message)
    {
    }

    public FilterValidationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class FilterCompiler(ObjectTypeRegistry registry)
{
    private static readonly long MinUnixTimeMilliseconds = DateTimeOffset.MinValue.ToUnixTimeMilliseconds();
    private static readonly long MaxUnixTimeMilliseconds = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();

    public Func<CrmRecord, bool> CompilePredicate(string objectTypeOrAlias, IReadOnlyList<QueryFilterGroup>? filterGroups, string? fullTextQuery = null)
    {
        var objectDef = registry.GetObjectType(objectTypeOrAlias);
        var canonicalTypeId = objectDef?.ObjectTypeId ?? registry.ResolveOrFallback(objectTypeOrAlias);

        Func<CrmRecord, bool>? groupsPredicate = null;
        if (filterGroups is { Count: > 0 })
        {
            var compiledGroups = new List<Func<CrmRecord, bool>>(filterGroups.Count);
            foreach (var group in filterGroups)
            {
                if (group.Filters.Count == 0)
                {
                    compiledGroups.Add(_ => true);
                    continue;
                }

                var compiledFilters = group.Filters
                    .Select(f => CompileFilter(canonicalTypeId, f))
                    .ToArray();

                compiledGroups.Add(record =>
                {
                    foreach (var filterFn in compiledFilters)
                    {
                        if (!filterFn(record))
                        {
                            return false;
                        }
                    }

                    return true;
                });
            }

            groupsPredicate = record =>
            {
                foreach (var groupFn in compiledGroups)
                {
                    if (groupFn(record))
                    {
                        return true;
                    }
                }

                return false;
            };
        }

        Func<CrmRecord, bool>? queryPredicate = null;
        if (!string.IsNullOrWhiteSpace(fullTextQuery))
        {
            var tokens = fullTextQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var searchableProps = objectDef?.SearchableProperties is { Count: > 0 } sp ? sp : null;

            queryPredicate = record =>
            {
                foreach (var token in tokens)
                {
                    var matched = false;
                    if (searchableProps is not null)
                    {
                        foreach (var prop in searchableProps)
                        {
                            var val = record.GetEffectivePropertyValue(prop);
                            if (!string.IsNullOrEmpty(val) && val.Contains(token, StringComparison.OrdinalIgnoreCase))
                            {
                                matched = true;
                                break;
                            }
                        }
                    }
                    else
                    {
                        foreach (var val in record.Properties.Values)
                        {
                            if (!string.IsNullOrEmpty(val) && val.Contains(token, StringComparison.OrdinalIgnoreCase))
                            {
                                matched = true;
                                break;
                            }
                        }

                        if (!matched && record.Id.Contains(token, StringComparison.OrdinalIgnoreCase))
                        {
                            matched = true;
                        }
                    }

                    if (!matched)
                    {
                        return false;
                    }
                }

                return true;
            };
        }

        return record =>
            (groupsPredicate is null || groupsPredicate(record)) &&
            (queryPredicate is null || queryPredicate(record));
    }

    public SearchExecutionResult Execute(string objectTypeOrAlias, IEnumerable<CrmRecord> records, SearchQuerySpec spec)
    {
        var canonicalTypeId = registry.ResolveOrFallback(objectTypeOrAlias);
        var predicate = CompilePredicate(canonicalTypeId, spec.FilterGroups, spec.Query);
        var filtered = records.Where(predicate).ToList();

        if (spec.Sorts is { Count: > 0 })
        {
            filtered = ApplySorts(canonicalTypeId, filtered, spec.Sorts);
        }

        var total = filtered.Count;
        var limit = Math.Clamp(spec.Limit, 1, 200);

        var offset = 0;
        if (!string.IsNullOrEmpty(spec.After))
        {
            // Support both record-id cursor and numeric offset cursor
            var idIndex = filtered.FindIndex(r => string.Equals(r.Id, spec.After, StringComparison.Ordinal));
            if (idIndex >= 0)
            {
                offset = idIndex + 1;
            }
            else if (int.TryParse(spec.After, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedOffset) && parsedOffset >= 0)
            {
                offset = parsedOffset;
            }
        }

        var page = filtered.Skip(offset).Take(limit).ToList();
        var hasMore = offset + page.Count < total;
        var nextAfter = hasMore && page.Count > 0 ? page[^1].Id : null;

        return new SearchExecutionResult(page, total, nextAfter);
    }

    private Func<CrmRecord, bool> CompileFilter(string canonicalTypeId, QueryFilter filter)
    {
        var propMeta = registry.GetProperty(canonicalTypeId, filter.PropertyName);
        var propType = propMeta?.Type.ToLowerInvariant() ?? "string";
        var op = filter.Operator.ToUpperInvariant();

        if (propType is "date" or "datetime")
        {
            ValidateDateFilterOperands(filter, op);
        }

        return op switch
        {
            "HAS_PROPERTY" => r => !string.IsNullOrEmpty(r.GetEffectivePropertyValue(filter.PropertyName)),
            "NOT_HAS_PROPERTY" => r => string.IsNullOrEmpty(r.GetEffectivePropertyValue(filter.PropertyName)),
            "EQ" => r => EqualsTyped(r.GetEffectivePropertyValue(filter.PropertyName), filter.Value, propType),
            "NEQ" => r => !EqualsTyped(r.GetEffectivePropertyValue(filter.PropertyName), filter.Value, propType),
            "LT" => r => r.GetEffectivePropertyValue(filter.PropertyName) is { Length: > 0 } val &&
                         CompareTyped(val, filter.Value, propType) < 0,
            "LTE" => r => r.GetEffectivePropertyValue(filter.PropertyName) is { Length: > 0 } val &&
                          CompareTyped(val, filter.Value, propType) <= 0,
            "GT" => r => r.GetEffectivePropertyValue(filter.PropertyName) is { Length: > 0 } val &&
                         CompareTyped(val, filter.Value, propType) > 0,
            "GTE" => r => r.GetEffectivePropertyValue(filter.PropertyName) is { Length: > 0 } val &&
                          CompareTyped(val, filter.Value, propType) >= 0,
            "BETWEEN" => r => r.GetEffectivePropertyValue(filter.PropertyName) is { Length: > 0 } val &&
                              CompareTyped(val, filter.Value, propType) >= 0 &&
                              CompareTyped(val, filter.HighValue, propType) <= 0,
            "IN" => r => MatchesAny(r.GetEffectivePropertyValue(filter.PropertyName), filter.Values, propType),
            "NOT_IN" => r => !MatchesAny(r.GetEffectivePropertyValue(filter.PropertyName), filter.Values, propType),
            "CONTAINS_TOKEN" => r => ContainsToken(r.GetEffectivePropertyValue(filter.PropertyName), filter.Value, propType),
            "NOT_CONTAINS_TOKEN" => r => !ContainsToken(r.GetEffectivePropertyValue(filter.PropertyName), filter.Value, propType),
            _ => throw new FilterValidationException($"Unsupported filter operator '{filter.Operator}' on property '{filter.PropertyName}'.")
        };
    }

    private List<CrmRecord> ApplySorts(string canonicalTypeId, List<CrmRecord> items, IReadOnlyList<QuerySort> sorts)
    {
        IOrderedEnumerable<CrmRecord>? ordered = null;
        foreach (var sort in sorts)
        {
            var propMeta = registry.GetProperty(canonicalTypeId, sort.PropertyName);
            var propType = propMeta?.Type.ToLowerInvariant() ?? "string";
            var comparer = new TypedValueComparer(propType);

            if (ordered is null)
            {
                ordered = sort.Descending
                    ? items.OrderByDescending(r => r.GetEffectivePropertyValue(sort.PropertyName), comparer)
                    : items.OrderBy(r => r.GetEffectivePropertyValue(sort.PropertyName), comparer);
            }
            else
            {
                ordered = sort.Descending
                    ? ordered.ThenByDescending(r => r.GetEffectivePropertyValue(sort.PropertyName), comparer)
                    : ordered.ThenBy(r => r.GetEffectivePropertyValue(sort.PropertyName), comparer);
            }
        }

        return ordered?.ToList() ?? items;
    }

    private static bool EqualsTyped(string? actual, string? expected, string propType)
    {
        if (actual is null && expected is null) return true;
        if (actual is null || expected is null) return false;

        return propType switch
        {
            "number" => TryParseDecimal(actual, out var a) && TryParseDecimal(expected, out var b)
                ? a == b
                : string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase),
            "bool" => bool.TryParse(actual, out var ba) && bool.TryParse(expected, out var bb)
                ? ba == bb
                : string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase),
            "date" or "datetime" => TryParseDate(actual, out var da) && TryParseDate(expected, out var db)
                ? da == db
                : string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase),
            "enumeration" => SplitMultiValue(actual).Any(tok => string.Equals(tok, expected, StringComparison.OrdinalIgnoreCase)),
            _ => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
        };
    }

    private static int CompareTyped(string? actual, string? target, string propType)
    {
        if (actual is null && target is null) return 0;
        if (actual is null) return -1;
        if (target is null) return 1;

        if (propType == "number" && TryParseDecimal(actual, out var da) && TryParseDecimal(target, out var db))
        {
            return da.CompareTo(db);
        }

        if ((propType is "date" or "datetime") && TryParseDate(actual, out var ta) && TryParseDate(target, out var tb))
        {
            return ta.CompareTo(tb);
        }

        return string.Compare(actual, target, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesAny(string? actual, IReadOnlyList<string>? values, string propType)
    {
        if (string.IsNullOrEmpty(actual) || values is null || values.Count == 0)
        {
            return false;
        }

        var actualTokens = SplitMultiValue(actual);
        foreach (var candidate in values)
        {
            if (actualTokens.Any(tok => EqualsTyped(tok, candidate, propType)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsToken(string? actual, string? token, string propType)
    {
        if (string.IsNullOrEmpty(actual) || string.IsNullOrEmpty(token))
        {
            return false;
        }

        if (propType == "enumeration")
        {
            return SplitMultiValue(actual).Any(t => t.Contains(token, StringComparison.OrdinalIgnoreCase));
        }

        return actual.Contains(token, StringComparison.OrdinalIgnoreCase);
    }

    private static string[] SplitMultiValue(string raw) =>
        raw.Contains(';', StringComparison.Ordinal)
            ? raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [raw];

    private static bool TryParseDecimal(string raw, out decimal value) =>
        decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out value);

    private static bool TryParseDate(string raw, out DateTimeOffset value)
    {
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms))
        {
            if (ms < MinUnixTimeMilliseconds || ms > MaxUnixTimeMilliseconds)
            {
                value = default;
                return false;
            }

            value = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            return true;
        }

        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out value);
    }

    private static void ValidateDateFilterOperands(QueryFilter filter, string op)
    {
        switch (op)
        {
            case "EQ":
            case "NEQ":
            case "LT":
            case "LTE":
            case "GT":
            case "GTE":
                ValidateDateOperand(filter.PropertyName, filter.Value);
                break;
            case "BETWEEN":
                ValidateDateOperand(filter.PropertyName, filter.Value);
                ValidateDateOperand(filter.PropertyName, filter.HighValue);
                break;
            case "IN":
            case "NOT_IN":
                if (filter.Values is not null)
                {
                    foreach (var v in filter.Values)
                    {
                        ValidateDateOperand(filter.PropertyName, v);
                    }
                }

                break;
        }
    }

    private static void ValidateDateOperand(string propertyName, string? value)
    {
        if (!string.IsNullOrEmpty(value) && IsOutOfRangeIntegerTimestamp(value))
        {
            throw new FilterValidationException(
                $"Timestamp '{value}' for property '{propertyName}' is outside the supported Unix millisecond range ({MinUnixTimeMilliseconds}..{MaxUnixTimeMilliseconds}).");
        }
    }

    private static bool IsOutOfRangeIntegerTimestamp(string value)
    {
        var trimmed = value.AsSpan().Trim();
        if (trimmed.IsEmpty)
        {
            return false;
        }

        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms))
        {
            return ms < MinUnixTimeMilliseconds || ms > MaxUnixTimeMilliseconds;
        }

        var start = trimmed[0] is '+' or '-' ? 1 : 0;
        if (start >= trimmed.Length)
        {
            return false;
        }

        for (var i = start; i < trimmed.Length; i++)
        {
            if (!char.IsAsciiDigit(trimmed[i]))
            {
                return false;
            }
        }

        return true;
    }

    private sealed class TypedValueComparer(string propType) : IComparer<string?>
    {
        public int Compare(string? x, string? y) => CompareTyped(x, y, propType);
    }
}
