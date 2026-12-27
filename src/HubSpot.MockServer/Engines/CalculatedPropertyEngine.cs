using System.Globalization;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Events;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Storage;

namespace DamianH.HubSpot.MockServer.Engines;

public sealed class CalculatedPropertyEngine(
    ObjectTypeRegistry registry,
    CrmRecordStore records,
    AssociationGraph associations,
    DomainEventBus eventBus) : IDomainEventSubscriber
{
    public int Order => 10;

    public void OnEvent(DomainEvent domainEvent, EventDispatchContext context)
    {
        switch (domainEvent.EventType)
        {
            case "record.created":
            case "record.propertyChanged":
            case "record.merged":
                if (!string.IsNullOrEmpty(domainEvent.ObjectTypeId) && !string.IsNullOrEmpty(domainEvent.RecordId))
                {
                    RecalculateRecordInternal(domainEvent.ObjectTypeId, domainEvent.RecordId, context, domainEvent.EventId, domainEvent.Depth);
                    RecalculateDependentRollups(domainEvent.ObjectTypeId, domainEvent.RecordId, context, domainEvent.EventId, domainEvent.Depth);
                }
                break;

            case "record.deleted":
                if (!string.IsNullOrEmpty(domainEvent.ObjectTypeId) && !string.IsNullOrEmpty(domainEvent.RecordId))
                {
                    RecalculateDependentRollups(domainEvent.ObjectTypeId, domainEvent.RecordId, context, domainEvent.EventId, domainEvent.Depth);
                }
                break;

            case "association.created":
            case "association.deleted":
                if (domainEvent.Data is not null)
                {
                    var fromType = domainEvent.ObjectTypeId;
                    var fromId = domainEvent.RecordId;
                    domainEvent.Data.TryGetValue("toObjectTypeId", out var toType);
                    domainEvent.Data.TryGetValue("toObjectId", out var toId);

                    if (!string.IsNullOrEmpty(fromType) && !string.IsNullOrEmpty(fromId))
                    {
                        RecalculateRecordInternal(fromType, fromId, context, domainEvent.EventId, domainEvent.Depth);
                    }

                    if (!string.IsNullOrEmpty(toType) && !string.IsNullOrEmpty(toId))
                    {
                        RecalculateRecordInternal(toType, toId, context, domainEvent.EventId, domainEvent.Depth);
                    }
                }
                break;
        }
    }

    public void RecalculateRecord(string objectTypeOrAlias, string recordId)
    {
        var objectTypeId = registry.ResolveOrFallback(objectTypeOrAlias);
        var context = new EventDispatchContext(Guid.NewGuid().ToString("N"), 16);
        RecalculateRecordInternal(objectTypeId, recordId, context, causationId: null, depth: 0);
    }

    public void RecalculateAllForProperty(string objectTypeOrAlias, string propertyName)
    {
        var objectTypeId = registry.ResolveOrFallback(objectTypeOrAlias);
        var prop = registry.GetProperty(objectTypeId, propertyName);
        if (prop is null || (!prop.Calculated && prop.Rollup is null && string.IsNullOrWhiteSpace(prop.CalculationFormula)))
        {
            return;
        }

        foreach (var rec in records.GetAll(objectTypeId))
        {
            RecalculateRecord(objectTypeId, rec.Id);
        }
    }

    private void RecalculateDependentRollups(
        string childObjectTypeId,
        string childRecordId,
        EventDispatchContext context,
        string? causationId,
        int depth)
    {
        var allCalculated = registry.GetCalculatedProperties();
        var parentTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var prop in allCalculated)
        {
            if (prop.Rollup is null) continue;
            var targetTypeId = registry.ResolveOrFallback(prop.Rollup.TargetObjectType);
            if (string.Equals(targetTypeId, childObjectTypeId, StringComparison.OrdinalIgnoreCase))
            {
                parentTypes.Add(prop.ObjectTypeId);
            }
        }

        foreach (var parentTypeId in parentTypes)
        {
            var edges = associations.GetAssociations(childObjectTypeId, childRecordId, parentTypeId);
            var visitedParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var edge in edges)
            {
                if (visitedParents.Add(edge.ToObjectId))
                {
                    RecalculateRecordInternal(parentTypeId, edge.ToObjectId, context, causationId, depth);
                }
            }
        }
    }

    private void RecalculateRecordInternal(
        string objectTypeId,
        string recordId,
        EventDispatchContext context,
        string? causationId,
        int depth)
    {
        var calcProps = OrderCalculatedPropertiesTopologically(registry.GetCalculatedProperties(objectTypeId));
        if (calcProps.Count == 0) return;

        var activeProps = new List<PropertyMetadata>(calcProps.Count);
        var enteredRuleKeys = new List<string>(calcProps.Count);

        try
        {
            foreach (var prop in calcProps)
            {
                var ruleKey = $"calc:{prop.Name}";
                if (!context.TryEnterRuleExecution(objectTypeId, recordId, ruleKey))
                {
                    continue;
                }

                enteredRuleKeys.Add(ruleKey);
                activeProps.Add(prop);
            }

            if (activeProps.Count == 0) return;

            const int maxAttempts = 64;
            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                var record = records.TryGet(objectTypeId, recordId);
                if (record is null) return;

                var expectedVersion = record.Version;
                var updates = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

                foreach (var prop in activeProps)
                {
                    string? computed = null;
                    if (prop.Rollup is not null)
                    {
                        computed = EvaluateRollup(objectTypeId, recordId, prop.Rollup);
                    }
                    else if (!string.IsNullOrWhiteSpace(prop.CalculationFormula))
                    {
                        computed = EvaluateFormula(prop.CalculationFormula, record);
                    }

                    record.Properties.TryGetValue(prop.Name, out var existing);
                    if (!string.Equals(existing, computed, StringComparison.Ordinal))
                    {
                        updates[prop.Name] = computed;
                        record.Properties[prop.Name] = computed;
                    }
                }

                if (updates.Count == 0) return;

                if (!records.TryUpdateIfVersionMatches(
                        objectTypeId,
                        recordId,
                        expectedVersion,
                        updates,
                        out var result,
                        out var versionMismatch,
                        ChangeAttribution.Calculated))
                {
                    if (versionMismatch)
                    {
                        continue;
                    }

                    return;
                }

                if (result is null || result.Changes.Count == 0) return;

                foreach (var change in result.Changes)
                {
                    eventBus.Publish(
                        "record.propertyChanged",
                        ChangeAttribution.Calculated,
                        objectTypeId,
                        recordId,
                        new Dictionary<string, string?>
                        {
                            ["propertyName"] = change.PropertyName,
                            ["oldValue"] = change.OldValue,
                            ["newValue"] = change.NewValue
                        },
                        correlationId: context.CorrelationId,
                        causationId: causationId,
                        depth: depth + 1);
                }

                return;
            }
        }
        finally
        {
            foreach (var ruleKey in enteredRuleKeys)
            {
                context.ExitRuleExecution(objectTypeId, recordId, ruleKey);
            }
        }
    }

    private static List<PropertyMetadata> OrderCalculatedPropertiesTopologically(IReadOnlyList<PropertyMetadata> calcProps)
    {
        if (calcProps.Count <= 1)
        {
            return [.. calcProps];
        }

        var byName = new Dictionary<string, PropertyMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in calcProps)
        {
            byName[prop.Name] = prop;
        }

        var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var dependents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in calcProps)
        {
            inDegree[prop.Name] = 0;
            dependents[prop.Name] = [];
        }

        foreach (var prop in calcProps)
        {
            if (string.IsNullOrWhiteSpace(prop.CalculationFormula))
            {
                continue;
            }

            foreach (var dep in ExtractFormulaIdentifiers(prop.CalculationFormula))
            {
                if (!string.Equals(dep, prop.Name, StringComparison.OrdinalIgnoreCase) && byName.ContainsKey(dep))
                {
                    dependents[dep].Add(prop.Name);
                    inDegree[prop.Name]++;
                }
            }
        }

        var queue = new Queue<PropertyMetadata>();
        foreach (var prop in calcProps)
        {
            if (inDegree[prop.Name] == 0)
            {
                queue.Enqueue(prop);
            }
        }

        var ordered = new List<PropertyMetadata>(calcProps.Count);
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!added.Add(current.Name)) continue;
            ordered.Add(current);

            foreach (var nextName in dependents[current.Name])
            {
                inDegree[nextName]--;
                if (inDegree[nextName] == 0)
                {
                    queue.Enqueue(byName[nextName]);
                }
            }
        }

        // Append any cyclic properties in original order so cycles terminate without stalling
        foreach (var prop in calcProps)
        {
            if (added.Add(prop.Name))
            {
                ordered.Add(prop);
            }
        }

        return ordered;
    }

    private static HashSet<string> ExtractFormulaIdentifiers(string formula)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;
        while (i < formula.Length)
        {
            var ch = formula[i];
            if (ch is '\'' or '"')
            {
                var quote = ch;
                i++;
                while (i < formula.Length && formula[i] != quote)
                {
                    if (formula[i] == '\\' && i + 1 < formula.Length) i++;
                    i++;
                }
                i++;
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i;
                while (i < formula.Length && (char.IsLetterOrDigit(formula[i]) || formula[i] == '_')) i++;
                var token = formula[start..i];
                // Skip function calls (followed by '(') and boolean/null literals
                var peek = i;
                while (peek < formula.Length && char.IsWhiteSpace(formula[peek])) peek++;
                if ((peek >= formula.Length || formula[peek] != '(') &&
                    !string.Equals(token, "true", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(token, "false", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(token, "null", StringComparison.OrdinalIgnoreCase))
                {
                    ids.Add(token);
                }
                continue;
            }

            i++;
        }

        return ids;
    }

    private string EvaluateRollup(string ownerObjectTypeId, string ownerRecordId, RollupConfig rollup)
    {
        var targetTypeId = registry.ResolveOrFallback(rollup.TargetObjectType);
        var edges = associations.GetAssociations(ownerObjectTypeId, ownerRecordId, targetTypeId);

        var targetRecords = new List<CrmRecord>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var edge in edges)
        {
            if (!seen.Add(edge.ToObjectId)) continue;
            var rec = records.TryGet(targetTypeId, edge.ToObjectId);
            if (rec is null) continue;

            if (!string.IsNullOrWhiteSpace(rollup.FilterProperty))
            {
                var filterActual = rec.GetEffectivePropertyValue(rollup.FilterProperty);
                if (!MatchesFilterValue(filterActual, rollup.FilterValue))
                {
                    continue;
                }
            }

            targetRecords.Add(rec);
        }

        var agg = rollup.Aggregation.ToUpperInvariant();
        if (agg == "COUNT")
        {
            if (string.IsNullOrWhiteSpace(rollup.TargetProperty) || rollup.TargetProperty == "*")
            {
                return targetRecords.Count.ToString(CultureInfo.InvariantCulture);
            }

            var nonEmpty = targetRecords.Count(r => !string.IsNullOrEmpty(r.GetEffectivePropertyValue(rollup.TargetProperty)));
            return nonEmpty.ToString(CultureInfo.InvariantCulture);
        }

        var numbers = new List<decimal>();
        foreach (var rec in targetRecords)
        {
            var raw = rec.GetEffectivePropertyValue(rollup.TargetProperty);
            if (decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var num))
            {
                numbers.Add(num);
            }
        }

        if (numbers.Count == 0)
        {
            return "0";
        }

        var value = agg switch
        {
            "SUM" => numbers.Sum(),
            "AVG" => numbers.Average(),
            "MIN" => numbers.Min(),
            "MAX" => numbers.Max(),
            _ => numbers.Sum()
        };

        return FormatDecimal(value);
    }

    private static bool MatchesFilterValue(string? actual, string? expected)
    {
        if (string.IsNullOrEmpty(expected))
        {
            return !string.IsNullOrEmpty(actual);
        }

        if (string.IsNullOrEmpty(actual))
        {
            return false;
        }

        if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // HubSpot `;`-delimited multi-select support
        var tokens = actual.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return tokens.Any(t => string.Equals(t, expected, StringComparison.OrdinalIgnoreCase));
    }

    public static string? EvaluateFormula(string formula, CrmRecord record)
    {
        try
        {
            var parser = new FormulaEvaluator(formula, record);
            var val = parser.Evaluate();
            return val switch
            {
                null => string.Empty,
                decimal d => FormatDecimal(d),
                bool b => b ? "true" : "false",
                string s => s,
                _ => Convert.ToString(val, CultureInfo.InvariantCulture)
            };
        }
        catch
        {
            return null;
        }
    }

    private static string FormatDecimal(decimal value)
    {
        var normalized = value / 1.000000000000000000000000000000m;
        return normalized.ToString(CultureInfo.InvariantCulture);
    }

    private sealed class FormulaEvaluator(string text, CrmRecord record)
    {
        private int _pos;

        public object? Evaluate()
        {
            var result = ParseOr();
            return result;
        }

        private void SkipWs()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos])) _pos++;
        }

        private bool Match(string token)
        {
            SkipWs();
            if (_pos + token.Length <= text.Length &&
                string.Compare(text, _pos, token, 0, token.Length, StringComparison.Ordinal) == 0)
            {
                _pos += token.Length;
                return true;
            }
            return false;
        }

        private object? ParseOr()
        {
            var left = ParseAnd();
            while (Match("||"))
            {
                var right = ParseAnd();
                left = ToBool(left) || ToBool(right);
            }
            return left;
        }

        private object? ParseAnd()
        {
            var left = ParseEquality();
            while (Match("&&"))
            {
                var right = ParseEquality();
                left = ToBool(left) && ToBool(right);
            }
            return left;
        }

        private object? ParseEquality()
        {
            var left = ParseComparison();
            while (true)
            {
                if (Match("=="))
                {
                    left = AreEqual(left, ParseComparison());
                }
                else if (Match("!="))
                {
                    left = !AreEqual(left, ParseComparison());
                }
                else
                {
                    break;
                }
            }
            return left;
        }

        private object? ParseComparison()
        {
            var left = ParseAdditive();
            while (true)
            {
                if (Match(">=")) left = CompareValues(left, ParseAdditive()) >= 0;
                else if (Match("<=")) left = CompareValues(left, ParseAdditive()) <= 0;
                else if (Match(">")) left = CompareValues(left, ParseAdditive()) > 0;
                else if (Match("<")) left = CompareValues(left, ParseAdditive()) < 0;
                else break;
            }
            return left;
        }

        private object? ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (true)
            {
                if (Match("+"))
                {
                    var right = ParseMultiplicative();
                    if (TryToDecimal(left, out var lNum) && TryToDecimal(right, out var rNum))
                    {
                        left = lNum + rNum;
                    }
                    else
                    {
                        left = ToStr(left) + ToStr(right);
                    }
                }
                else if (Match("-"))
                {
                    var right = ParseMultiplicative();
                    left = ToDecimalOrZero(left) - ToDecimalOrZero(right);
                }
                else
                {
                    break;
                }
            }
            return left;
        }

        private object? ParseMultiplicative()
        {
            var left = ParseUnary();
            while (true)
            {
                if (Match("*"))
                {
                    left = ToDecimalOrZero(left) * ToDecimalOrZero(ParseUnary());
                }
                else if (Match("/"))
                {
                    var denom = ToDecimalOrZero(ParseUnary());
                    left = denom == 0m ? 0m : ToDecimalOrZero(left) / denom;
                }
                else
                {
                    break;
                }
            }
            return left;
        }

        private object? ParseUnary()
        {
            if (Match("!")) return !ToBool(ParseUnary());
            if (Match("-")) return -ToDecimalOrZero(ParseUnary());
            if (Match("+")) return ToDecimalOrZero(ParseUnary());
            return ParsePrimary();
        }

        private object? ParsePrimary()
        {
            SkipWs();
            if (_pos >= text.Length) return null;

            if (Match("("))
            {
                var inner = ParseOr();
                Match(")");
                return inner;
            }

            // String literal
            if (text[_pos] is '"' or '\'')
            {
                var quote = text[_pos++];
                var start = _pos;
                var sb = new System.Text.StringBuilder();
                while (_pos < text.Length && text[_pos] != quote)
                {
                    if (text[_pos] == '\\' && _pos + 1 < text.Length)
                    {
                        _pos++;
                    }
                    sb.Append(text[_pos++]);
                }
                if (_pos < text.Length) _pos++;
                return sb.ToString();
            }

            // Number literal
            if (char.IsDigit(text[_pos]) || (text[_pos] == '.' && _pos + 1 < text.Length && char.IsDigit(text[_pos + 1])))
            {
                var start = _pos;
                while (_pos < text.Length && (char.IsDigit(text[_pos]) || text[_pos] == '.')) _pos++;
                var numStr = text[start.._pos];
                return decimal.TryParse(numStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0m;
            }

            // Identifier or function call
            if (char.IsLetter(text[_pos]) || text[_pos] == '_')
            {
                var start = _pos;
                while (_pos < text.Length && (char.IsLetterOrDigit(text[_pos]) || text[_pos] == '_' || text[_pos] == '.')) _pos++;
                var ident = text[start.._pos];

                if (Match("("))
                {
                    var args = new List<object?>();
                    SkipWs();
                    if (_pos < text.Length && text[_pos] != ')')
                    {
                        do
                        {
                            args.Add(ParseOr());
                        } while (Match(","));
                    }
                    Match(")");
                    return InvokeFunction(ident, args);
                }

                if (ident.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
                if (ident.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
                if (ident.Equals("null", StringComparison.OrdinalIgnoreCase)) return null;

                var propVal = record.GetEffectivePropertyValue(ident);
                if (decimal.TryParse(propVal, NumberStyles.Any, CultureInfo.InvariantCulture, out var propNum))
                {
                    return propNum;
                }
                return propVal ?? string.Empty;
            }

            return null;
        }

        private static object? InvokeFunction(string name, List<object?> args) =>
            name.ToUpperInvariant() switch
            {
                "IF" => args.Count >= 3 ? (ToBool(args[0]) ? args[1] : args[2]) : null,
                "CONCAT" => string.Concat(args.Select(ToStr)),
                "ROUND" => args.Count >= 1
                    ? Math.Round(ToDecimalOrZero(args[0]), args.Count >= 2 ? (int)ToDecimalOrZero(args[1]) : 0, MidpointRounding.AwayFromZero)
                    : 0m,
                "ABS" => args.Count >= 1 ? Math.Abs(ToDecimalOrZero(args[0])) : 0m,
                "MIN" => args.Count > 0 ? args.Select(ToDecimalOrZero).Min() : 0m,
                "MAX" => args.Count > 0 ? args.Select(ToDecimalOrZero).Max() : 0m,
                "COALESCE" => args.FirstOrDefault(a => a is not null && !string.IsNullOrEmpty(ToStr(a))),
                "LEN" => args.Count >= 1 ? (decimal)ToStr(args[0]).Length : 0m,
                "LOWER" => args.Count >= 1 ? ToStr(args[0]).ToLowerInvariant() : string.Empty,
                "UPPER" => args.Count >= 1 ? ToStr(args[0]).ToUpperInvariant() : string.Empty,
                "CONTAINS" => args.Count >= 2 && ToStr(args[0]).Contains(ToStr(args[1]), StringComparison.OrdinalIgnoreCase),
                "COUNT_TOKENS" => args.Count >= 1
                    ? (decimal)ToStr(args[0]).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length
                    : 0m,
                "HAS_TOKEN" => args.Count >= 2 &&
                    ToStr(args[0])
                        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Any(t => string.Equals(t, ToStr(args[1]), StringComparison.OrdinalIgnoreCase)),
                "DAYS_BETWEEN" => args.Count >= 2 && TryParseDate(args[0], out var d1) && TryParseDate(args[1], out var d2)
                    ? (decimal)(d2 - d1).TotalDays
                    : 0m,
                _ => null
            };

        private static bool TryParseDate(object? val, out DateTimeOffset dto)
        {
            var s = ToStr(val);
            if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms))
            {
                dto = DateTimeOffset.FromUnixTimeMilliseconds(ms);
                return true;
            }
            return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dto);
        }

        private static bool TryToDecimal(object? val, out decimal d)
        {
            if (val is decimal dec)
            {
                d = dec;
                return true;
            }

            if (val is string s && !string.IsNullOrWhiteSpace(s) &&
                decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out dec))
            {
                d = dec;
                return true;
            }

            d = 0m;
            return false;
        }

        private static decimal ToDecimalOrZero(object? val) => TryToDecimal(val, out var d) ? d : 0m;

        private static string ToStr(object? val) => val switch
        {
            null => string.Empty,
            string s => s,
            decimal d => FormatDecimal(d),
            bool b => b ? "true" : "false",
            _ => Convert.ToString(val, CultureInfo.InvariantCulture) ?? string.Empty
        };

        private static bool ToBool(object? val) => val switch
        {
            null => false,
            bool b => b,
            decimal d => d != 0m,
            string s => !string.IsNullOrWhiteSpace(s) && !s.Equals("false", StringComparison.OrdinalIgnoreCase) && s != "0",
            _ => true
        };

        private static bool AreEqual(object? a, object? b)
        {
            if (TryToDecimal(a, out var da) && TryToDecimal(b, out var db))
            {
                return da == db;
            }
            return string.Equals(ToStr(a), ToStr(b), StringComparison.OrdinalIgnoreCase);
        }

        private static int CompareValues(object? a, object? b)
        {
            if (TryToDecimal(a, out var da) && TryToDecimal(b, out var db))
            {
                return da.CompareTo(db);
            }
            return string.Compare(ToStr(a), ToStr(b), StringComparison.OrdinalIgnoreCase);
        }
    }
}
