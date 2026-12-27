using System.Text;
using System.Text.RegularExpressions;

// Kiota emits a full copy of every model into each area's own Models namespace, so areas of one domain project carry
// many byte-identical types (ErrorDetail, Paging, ...). Types identical across areas (apart from the area namespace)
// are moved once into the domain's shared "{Version}.{Domain}.Models" namespace and every reference is rewritten.
internal static partial class ModelDeduplicator
{
    internal const string SharedFolder = "Models";
    private const string Placeholder = "\u0001AREA\u0001";

    internal sealed record Result(int SharedTypes, int RemovedFiles);

    internal static Result Run(string clientsRoot, IReadOnlyList<GenerationEntry> entries)
    {
        var sharedTypes = 0;
        var removedFiles = 0;
        foreach (var domain in entries
                     .GroupBy(entry => Path.Join(entry.Version, entry.Group), StringComparer.Ordinal)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var first = domain.First();
            var result = RunDomain(
                Path.Join(clientsRoot, domain.Key),
                $"{Generator.PackagePrefix}.{first.Version}.{first.Group}",
                domain.Select(entry => entry.Name).Order(StringComparer.Ordinal).ToList());
            sharedTypes += result.SharedTypes;
            removedFiles += result.RemovedFiles;
        }

        return new Result(sharedTypes, removedFiles);
    }

    internal static Result RunDomain(string domainRoot, string domainNamespace, IReadOnlyList<string> areas)
    {
        if (areas.Contains(SharedFolder, StringComparer.Ordinal) || Directory.Exists(Path.Join(domainRoot, SharedFolder)))
        {
            return new Result(0, 0);
        }

        var sharedNamespace = $"{domainNamespace}.{SharedFolder}";

        // name -> area -> normalized model text
        var models = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
        var ineligible = new HashSet<string>(StringComparer.Ordinal);
        foreach (var area in areas)
        {
            var modelsDir = Path.Join(domainRoot, area, SharedFolder);
            if (!Directory.Exists(modelsDir))
            {
                continue;
            }

            var areaNamespace = $"{domainNamespace}.{area}";
            foreach (var file in Directory.EnumerateFiles(modelsDir, "*.cs"))
            {
                var normalized = File.ReadAllText(file).Replace(areaNamespace + ".", Placeholder + ".", StringComparison.Ordinal);
                // Only models whose sole area-namespace references are to sibling models can move.
                var remainder = normalized
                    .Replace($"namespace {Placeholder}.{SharedFolder}\n", "", StringComparison.Ordinal)
                    .Replace($"namespace {Placeholder}.{SharedFolder}\r\n", "", StringComparison.Ordinal)
                    .Replace($"{Placeholder}.{SharedFolder}.", "", StringComparison.Ordinal);
                var name = Path.GetFileNameWithoutExtension(file);
                if (remainder.Contains(Placeholder, StringComparison.Ordinal) || normalized.Contains(areaNamespace, StringComparison.Ordinal))
                {
                    ineligible.Add(name);
                    continue;
                }

                if (!models.TryGetValue(name, out var byArea))
                {
                    models[name] = byArea = new SortedDictionary<string, string>(StringComparer.Ordinal);
                }
                byArea[area] = normalized;
            }
        }

        // A type is shared only when every area's copy is identical (ignoring doc comments), so a name never exists in
        // both the shared and an area namespace (consumers can import both without ambiguity).
        var shared = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var (name, byArea) in models)
        {
            if (byArea.Count >= 2 && !ineligible.Contains(name) &&
                byArea.Values.Select(StripDocComments).Distinct(StringComparer.Ordinal).Take(2).Count() == 1)
            {
                shared[name] = new SortedSet<string>(byArea.Keys, StringComparer.Ordinal);
            }
        }

        // ... and every model it references is shared too.
        var references = shared.Keys.ToDictionary(
            name => name,
            name => ModelReference()
                .Matches(MostCommon(models[name]))
                .Select(match => match.Groups[1].Value)
                .Where(reference => reference != name)
                .ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);
        bool changed;
        do
        {
            changed = false;
            foreach (var name in shared.Keys.ToList())
            {
                if (references[name].Any(reference => !shared.ContainsKey(reference)))
                {
                    shared.Remove(name);
                    changed = true;
                }
            }
        }
        while (changed);

        if (shared.Count == 0)
        {
            return new Result(0, 0);
        }

        var sharedDir = Path.Join(domainRoot, SharedFolder);
        Directory.CreateDirectory(sharedDir);
        var removed = 0;
        foreach (var (name, set) in shared)
        {
            var text = MostCommon(models[name])
                .Replace($"{Placeholder}.{SharedFolder}", sharedNamespace, StringComparison.Ordinal);
            File.WriteAllText(Path.Join(sharedDir, name + ".cs"), text, Utf8NoBom);
            foreach (var area in set)
            {
                File.Delete(Path.Join(domainRoot, area, SharedFolder, name + ".cs"));
                removed++;
            }
        }

        foreach (var area in areas)
        {
            var areaRoot = Path.Join(domainRoot, area);
            if (!Directory.Exists(areaRoot))
            {
                continue;
            }

            var areaModels = $"{domainNamespace}.{area}.{SharedFolder}";
            var reference = new Regex($@"global::{Regex.Escape(areaModels)}\.([A-Za-z_][A-Za-z0-9_]*)(?![A-Za-z0-9_])", RegexOptions.CultureInvariant);
            var modelsDir = Path.Join(areaRoot, SharedFolder);
            var emptied = Directory.Exists(modelsDir) && !Directory.EnumerateFileSystemEntries(modelsDir).Any();
            if (emptied)
            {
                Directory.Delete(modelsDir);
            }

            var usingLine = new Regex($@"^using {Regex.Escape(areaModels)};\r?\n", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            foreach (var file in Directory.EnumerateFiles(areaRoot, "*.cs", SearchOption.AllDirectories))
            {
                var original = File.ReadAllText(file);
                var text = reference.Replace(original, match =>
                    shared.TryGetValue(match.Groups[1].Value, out var set) && set.Contains(area)
                        ? $"global::{sharedNamespace}.{match.Groups[1].Value}"
                        : match.Value);
                if (emptied)
                {
                    text = usingLine.Replace(text, "");
                }

                if (!ReferenceEquals(text, original) && text != original)
                {
                    File.WriteAllText(file, text, Utf8NoBom);
                }
            }
        }

        return new Result(shared.Count, removed);
    }

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static string StripDocComments(string text) => DocCommentLine().Replace(text, "");

    // The most frequent exact copy (so the most common doc comments win); ties go to the ordinally first area.
    private static string MostCommon(SortedDictionary<string, string> byArea) =>
        byArea.GroupBy(item => item.Value, StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.First().Key, StringComparer.Ordinal)
            .First().Key;

    [GeneratedRegex(@"^[ \t]*///.*\r?\n", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DocCommentLine();

    [GeneratedRegex(@"global::\u0001AREA\u0001\.Models\.([A-Za-z_][A-Za-z0-9_]*)(?![A-Za-z0-9_])", RegexOptions.CultureInvariant)]
    private static partial Regex ModelReference();
}
