using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Hoists structurally identical inline <c>oneOf</c>/<c>anyOf</c>/<c>enum</c> schemas that occur at least twice in an
/// OpenAPI document into named component schemas, so Kiota emits one shared type instead of one type per occurrence.
/// </summary>
internal static class SpecTransformer
{
    private static readonly HashSet<string> IgnoredKeywords = new(StringComparer.Ordinal) { "description", "example", "examples", "title" };

    internal static IReadOnlyList<HoistedSchema> Transform(JsonObject spec, IReadOnlyDictionary<string, string>? nameOverrides = null)
    {
        nameOverrides ??= new Dictionary<string, string>();
        var components = spec["components"] as JsonObject ?? (JsonObject)(spec["components"] = new JsonObject());
        var schemas = components["schemas"] as JsonObject ?? (JsonObject)(components["schemas"] = new JsonObject());
        var used = new HashSet<string>(schemas.Select(pair => pair.Key), StringComparer.OrdinalIgnoreCase);
        var hoisted = new List<HoistedSchema>();

        while (true)
        {
            var duplicates = Collect(spec)
                .GroupBy(occurrence => occurrence.Hash, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.ToList())
                .ToList();
            if (duplicates.Count == 0)
            {
                return hoisted;
            }

            // Only hoist outermost duplicates per pass; nested duplicates collapse with them or are handled next pass.
            var duplicateNodes = new HashSet<JsonNode>(
                duplicates.SelectMany(group => group).Select(occurrence => (JsonNode)occurrence.Node),
                ReferenceEqualityComparer.Instance);
            duplicates = duplicates
                .Where(group => !HasAncestorIn(group[0].Node, duplicateNodes))
                .OrderByDescending(group => group.Count)
                .ThenBy(group => group[0].Hash, StringComparer.Ordinal)
                .ToList();

            var hintCounts = duplicates
                .GroupBy(group => Pascal(TopHint(group)), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

            foreach (var group in duplicates)
            {
                var name = ChooseName(group, nameOverrides, hintCounts, used);
                used.Add(name);
                var definition = group[0].Node.DeepClone();
                schemas[name] = definition;
                var definitionDescription = definition["description"]?.GetValue<string>();
                foreach (var occurrence in group)
                {
                    var reference = new JsonObject { ["$ref"] = $"#/components/schemas/{name}" };
                    var description = occurrence.Node["description"]?.GetValue<string>();
                    if (description is not null && description != definitionDescription)
                    {
                        reference["description"] = description;
                    }
                    occurrence.Node.ReplaceWith(reference);
                }

                var kind = definition["enum"] is not null ? "enum" : definition["oneOf"] is not null ? "oneOf" : "anyOf";
                var members = ((JsonArray)(definition["enum"] ?? definition["oneOf"] ?? definition["anyOf"])!).Count;
                hoisted.Add(new(name, kind, members, group.Count));
            }
        }
    }

    private static string ChooseName(
        List<Occurrence> group, IReadOnlyDictionary<string, string> overrides,
        Dictionary<string, int> hintCounts, HashSet<string> used)
    {
        var hint = TopHint(group);
        if (overrides.TryGetValue(hint, out var overridden) && !used.Contains(overridden))
        {
            return overridden;
        }

        var name = Pascal(hint);
        if (hintCounts[name] > 1 || used.Contains(name))
        {
            var owners = group.Select(occurrence => occurrence.Owner).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).ToList();
            var prefix = CommonPascalPrefix(owners);
            name = Pascal(prefix.Length >= 3 ? prefix : owners[0]) + Pascal(hint);
            if (used.Contains(name))
            {
                name = Pascal(owners[0]) + Pascal(hint);
            }
        }

        var unique = name;
        for (var suffix = 2; used.Contains(unique); suffix++)
        {
            unique = name + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return unique;
    }

    private static string TopHint(List<Occurrence> group) => group
        .GroupBy(occurrence => occurrence.Hint, StringComparer.Ordinal)
        .OrderByDescending(hints => hints.Count())
        .ThenBy(hints => hints.Key, StringComparer.Ordinal)
        .First().Key;

    private static string CommonPascalPrefix(List<string> values)
    {
        var prefix = values[0];
        foreach (var value in values)
        {
            while (!value.StartsWith(prefix, StringComparison.Ordinal))
            {
                prefix = prefix[..^1];
            }
        }
        // Trim back to a PascalCase word boundary so "PublicConversation"/"PublicContact" yields "Public", not "PublicCo".
        while (prefix.Length > 0 && values.Any(value => value.Length > prefix.Length && !char.IsUpper(value[prefix.Length])))
        {
            prefix = prefix[..^1];
        }
        return prefix;
    }

    internal static string Pascal(string value)
    {
        var builder = new StringBuilder(value.Length);
        var upper = true;
        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character))
            {
                upper = true;
                continue;
            }
            builder.Append(upper ? char.ToUpperInvariant(character) : character);
            upper = false;
        }
        return builder.Length == 0 ? "Value" : builder.ToString();
    }

    private static bool HasAncestorIn(JsonNode node, HashSet<JsonNode> nodes)
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            if (nodes.Contains(parent))
            {
                return true;
            }
        }
        return false;
    }

    private static List<Occurrence> Collect(JsonObject spec)
    {
        var occurrences = new List<Occurrence>();
        if (spec["components"]?["schemas"] is JsonObject schemas)
        {
            foreach (var (name, schema) in schemas)
            {
                if (schema is JsonObject component)
                {
                    VisitSchemaChildren(component, name, name, occurrences);
                }
            }
        }

        if (spec["paths"] is JsonObject paths)
        {
            foreach (var (path, item) in paths)
            {
                if (item is not JsonObject operations)
                {
                    continue;
                }
                foreach (var (method, operation) in operations)
                {
                    var owner = Pascal(operation?["operationId"]?.GetValue<string>() ?? method + path);
                    Visit(operation, "Value", false, owner, occurrences);
                }
            }
        }

        foreach (var section in new[] { "parameters", "requestBodies", "responses" })
        {
            if (spec["components"]?[section] is JsonObject entries)
            {
                foreach (var (name, entry) in entries)
                {
                    Visit(entry, "Value", false, Pascal(name), occurrences);
                }
            }
        }
        return occurrences;
    }

    private static void Visit(JsonNode? node, string hint, bool isSchema, string owner, List<Occurrence> occurrences)
    {
        switch (node)
        {
            case JsonArray array:
                foreach (var item in array)
                {
                    Visit(item, hint, isSchema, owner, occurrences);
                }
                break;
            case JsonObject obj:
                if (isSchema && IsCandidate(obj))
                {
                    occurrences.Add(new(obj, hint, owner, Hash(obj)));
                }
                if (isSchema)
                {
                    VisitSchemaChildren(obj, hint, owner, occurrences);
                    break;
                }
                foreach (var (key, value) in obj)
                {
                    if (key is "example" or "examples")
                    {
                        continue;
                    }
                    if (key == "schema")
                    {
                        Visit(value, obj["name"]?.GetValue<string>() ?? hint, true, owner, occurrences);
                    }
                    else
                    {
                        Visit(value, hint, false, owner, occurrences);
                    }
                }
                break;
        }
    }

    private static void VisitSchemaChildren(JsonObject schema, string hint, string owner, List<Occurrence> occurrences)
    {
        foreach (var (key, value) in schema)
        {
            switch (key)
            {
                case "properties" when value is JsonObject properties:
                    foreach (var (propertyName, property) in properties)
                    {
                        Visit(property, propertyName, true, owner, occurrences);
                    }
                    break;
                case "items" or "additionalProperties" or "not":
                    Visit(value, hint, true, owner, occurrences);
                    break;
                case "oneOf" or "anyOf" or "allOf" when value is JsonArray members:
                    foreach (var member in members)
                    {
                        Visit(member, hint, true, owner, occurrences);
                    }
                    break;
            }
        }
    }

    private static bool IsCandidate(JsonObject schema) =>
        schema["$ref"] is null &&
        (schema["oneOf"] is JsonArray { Count: > 1 } || schema["anyOf"] is JsonArray { Count: > 1 } || schema["enum"] is JsonArray);

    private static string Hash(JsonNode node)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteCanonical(writer, node);
        }
        return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                writer.WriteStartObject();
                foreach (var (key, value) in obj.Where(pair => !IgnoredKeywords.Contains(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(key);
                    WriteCanonical(writer, value);
                }
                writer.WriteEndObject();
                break;
            case JsonArray array:
                writer.WriteStartArray();
                foreach (var item in array)
                {
                    WriteCanonical(writer, item);
                }
                writer.WriteEndArray();
                break;
            case null:
                writer.WriteNullValue();
                break;
            default:
                node.WriteTo(writer);
                break;
        }
    }

    private sealed record Occurrence(JsonObject Node, string Hint, string Owner, string Hash);
}

internal sealed record HoistedSchema(string Name, string Kind, int Members, int Uses);
