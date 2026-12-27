using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

return await Generator.RunAsync();

internal static partial class Generator
{
    internal const string CatalogUrl = "https://api.hubspot.com/public/api/spec/v1/specs";
    internal const string PackagePrefix = "DamianH.HubSpot.KiotaClient";

    // Names for hoisted schemas whose property-name-derived name would be meaningless, keyed by "{Group}/{Name}".
    internal static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> HoistedNameOverrides =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
        {
            ["CMS/MediaBridge"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["inputs"] = "PropertyExpression" },
        };

    internal static async Task<int> RunAsync()
    {
        var root = FindRepositoryRoot(AppContext.BaseDirectory);
        using var client = new HttpClient();
        var catalog = await client.GetFromJsonAsync<HubSpotApiCatalog>(CatalogUrl)
            ?? throw new InvalidDataException("HubSpot returned a null API catalog.");
        var entries = GetEntries(catalog);
        await RunAsyncCommand("dotnet", ["tool", "restore"], root);
        var specs = Path.Join(Path.GetTempPath(), $"hubspot-specs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(specs);
        try
        {
            return await GenerateAsync(root, entries, async (entry, output) =>
            {
                var specPath = Path.Join(specs, entry.NamespaceName + ".json");
                var hoisted = await PrepareSpecAsync(client, entry, specPath);
                Console.WriteLine($"  {entry.RelativePath}: hoisted {hoisted.Count} shared schema(s)");
                await RunAsyncCommand("dotnet",
                    ["tool", "run", "kiota", "generate", "--openapi", specPath,
                     "--language", "csharp", "--output", output, "--class-name", entry.ClassName,
                     "--namespace-name", entry.NamespaceName], root);
                await RewriteLockDescriptionLocationAsync(output, specPath, entry.OpenApi);
            });
        }
        finally
        {
            Directory.Delete(specs, true);
        }
    }

    private static Task RunAsyncCommand(string command, string[] args, string root) =>
        SimpleExec.Command.RunAsync(command, args, workingDirectory: root);

    internal static async Task<IReadOnlyList<HoistedSchema>> PrepareSpecAsync(HttpClient client, GenerationEntry entry, string specPath)
    {
        string? text = null;
        for (var attempt = 1; text is null; attempt++)
        {
            try
            {
                text = await client.GetStringAsync(entry.OpenApi);
            }
            catch (HttpRequestException) when (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
            }
        }

        var spec = JsonNode.Parse(text) as JsonObject
            ?? throw new InvalidDataException($"OpenAPI document for {entry.RelativePath} is not a JSON object.");
        var hoisted = SpecTransformer.Transform(spec, HoistedNameOverrides.GetValueOrDefault(entry.Area));
        await File.WriteAllTextAsync(specPath, spec.ToJsonString());
        return hoisted;
    }

    internal static async Task RewriteLockDescriptionLocationAsync(string output, string localSpec, string url)
    {
        var lockPath = Path.Join(output, "kiota-lock.json");
        var lockFile = JsonNode.Parse(await File.ReadAllTextAsync(lockPath)) as JsonObject
            ?? throw new InvalidDataException("Kiota lock file is not a JSON object.");
        // Kiota records a local description path relative to the output directory.
        var location = lockFile["descriptionLocation"]?.GetValue<string>();
        if (location is null || location.Contains("://", StringComparison.Ordinal) ||
            !string.Equals(Path.GetFullPath(location, Path.GetFullPath(output)), Path.GetFullPath(localSpec),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new InvalidDataException("Kiota lock file does not reference the pre-processed OpenAPI document.");
        }
        lockFile["descriptionLocation"] = url;
        await File.WriteAllTextAsync(lockPath, lockFile.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    internal static string FindRepositoryRoot(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Join(directory.FullName, "tool", "Generate", "Generate.csproj")) &&
                File.Exists(Path.Join(directory.FullName, "src", "Clients", "Directory.Build.props")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Cannot locate the HubSpot repository from the generator executable.");
    }

    internal static List<GenerationEntry> GetEntries(HubSpotApiCatalog catalog)
    {
        if (catalog.Results is not { Count: > 0 })
        {
            throw new InvalidDataException("HubSpot returned an empty API catalog.");
        }

        var entries = new List<GenerationEntry>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var api in catalog.Results)
        {
            if (api is null)
            {
                throw new InvalidDataException("HubSpot returned a null API entry.");
            }
            if (api.Versions is not { Count: > 0 })
            {
                throw new InvalidDataException($"API '{api.Name}' has no versions.");
            }

            var group = Sanitize(api.Group, false);
            var name = Sanitize(api.Name, true);
            foreach (var version in api.Versions)
            {
                if (version is null)
                {
                    throw new InvalidDataException($"API '{api.Name}' has a null version.");
                }
                var label = "V" + Sanitize(version.Version, true, true);
                if (!Uri.TryCreate(version.OpenApi, UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps || uri.Host != "api.hubspot.com" ||
                    !uri.AbsolutePath.StartsWith("/public/api/spec/", StringComparison.Ordinal) ||
                    uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
                {
                    throw new InvalidDataException($"Invalid OpenAPI URL for {group}/{name}/{label}.");
                }

                var path = Path.Join(label, group, name);
                if (!paths.Add(path))
                {
                    throw new InvalidDataException($"Duplicate generated client identity: {path}.");
                }

                entries.Add(new(path, version.OpenApi,
                    $"HubSpot{group}{name}Client",
                    $"{PackagePrefix}.{label}.{group}.{name}",
                    group, name, label));
            }
        }

        return entries.OrderBy(entry => entry.RelativePath, StringComparer.Ordinal).ToList();
    }

    private static string Sanitize(string? value, bool removeHyphens, bool version = false)
    {
        var sanitized = value?.Replace(" ", "");
        if (removeHyphens)
        {
            sanitized = sanitized?.Replace("-", "");
        }
        if (removeHyphens && !version)
        {
            sanitized = sanitized?.Replace("(", "").Replace(")", "");
        }
        if (version)
        {
            sanitized = sanitized?.Replace(".", "");
        }

        if (string.IsNullOrEmpty(sanitized) ||
            !(version ? VersionPattern() : IdentifierPattern()).IsMatch(sanitized))
        {
            throw new InvalidDataException($"Invalid catalog identifier: '{value}'.");
        }

        return sanitized;
    }

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex(@"\A[0-9][A-Za-z0-9_]*\z")]
    private static partial Regex VersionPattern();

    internal static async Task<int> GenerateAsync(
        string root, IReadOnlyList<GenerationEntry> entries, Func<GenerationEntry, string, Task> generate)
    {
        if (entries.Count == 0)
        {
            throw new InvalidDataException("Cannot generate an empty catalog.");
        }

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Join(root, ".config", "dotnet-tools.json")));
        var kiotaVersion = manifest.RootElement.GetProperty("tools").GetProperty("microsoft.openapi.kiota")
            .GetProperty("version").GetString()
            ?? throw new InvalidDataException("The Kiota tool manifest must specify a version.");
        var src = Path.Join(root, "src");
        var output = Path.Join(src, ClientsFolder);
        var staging = Path.Join(src, $"{ClientsFolder}.staging-{Guid.NewGuid():N}");
        var backup = Path.Join(src, $"{ClientsFolder}.backup-{Guid.NewGuid():N}");
        var failureReport = Path.Join(output, FailureReportFile);
        var report = new List<string> { $"Catalog: {CatalogUrl}", $"Kiota: {kiotaVersion}", $"Expected clients: {entries.Count}", "Succeeded:" };
        var succeeded = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        var failures = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        Directory.CreateDirectory(staging);
        try
        {
            await Parallel.ForEachAsync(entries, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (entry, _) =>
            {
                var destination = Path.Join(staging, entry.RelativePath);
                Console.WriteLine($"Generating {entry.RelativePath}");
                try
                {
                    await generate(entry, destination);
                    var lockPath = Path.Join(destination, "kiota-lock.json");
                    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(lockPath));
                    if (document.RootElement.GetProperty("descriptionLocation").GetString() != entry.OpenApi ||
                        document.RootElement.GetProperty("kiotaVersion").GetString() != kiotaVersion ||
                        document.RootElement.GetProperty("clientClassName").GetString() != entry.ClassName ||
                        document.RootElement.GetProperty("clientNamespaceName").GetString() != entry.NamespaceName)
                    {
                        throw new InvalidDataException("Generated lock does not match the requested source, identity, or pinned Kiota version.");
                    }

                    succeeded[entry.RelativePath] = $"  {entry.RelativePath}: {entry.OpenApi}";
                }
                catch (Exception ex) when (ex is SimpleExec.ExitCodeException or IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or HttpRequestException)
                {
                    failures[entry.RelativePath] = $"  {entry.RelativePath}: {entry.OpenApi}{Environment.NewLine}    {ex.Message}";
                    Console.Error.WriteLine(failures[entry.RelativePath]);
                }
            });

            report.AddRange(succeeded.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => item.Value));
            report.Add("Failed:");
            report.AddRange(failures.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => item.Value));
            if (failures.Count != 0)
            {
                Directory.CreateDirectory(output);
                await File.WriteAllLinesAsync(failureReport, report);
                Console.Error.WriteLine($"Generation failed; existing clients were preserved. See {failureReport}");
                return 1;
            }

            var actual = Directory.GetFiles(staging, "kiota-lock.json", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(staging, Path.GetDirectoryName(path)!))
                .ToHashSet(StringComparer.Ordinal);
            if (!actual.SetEquals(entries.Select(entry => entry.RelativePath)))
            {
                throw new InvalidDataException("Generated client inventory does not exactly match the catalog.");
            }

            var deduplicated = ModelDeduplicator.Run(staging, entries);
            report.Insert(3, $"Shared models: {deduplicated.SharedTypes} types replace {deduplicated.RemovedFiles} per-area copies");
            await WriteProjectsAsync(staging, entries);
            await File.WriteAllLinesAsync(Path.Join(staging, GeneratedReportFile), report);
            CopyHandWrittenRootFiles(output, staging);
            PromoteStagingDirectory(staging, output, backup);
            if (File.Exists(failureReport))
            {
                File.Delete(failureReport);
            }
            await WriteTraversalProjectAsync(root, entries);
            Console.WriteLine($"Generated all {entries.Count} clients successfully.");
            return 0;
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, true);
            }
        }
    }

    internal const string ClientsFolder = "Clients";
    internal const string GeneratedReportFile = "generated-report.txt";
    internal const string FailureReportFile = "generated-report-failed.txt";
    internal const string TraversalSdk = "Microsoft.Build.Traversal/4.1.82";
    private const string GeneratedHeader = "<!-- <auto-generated> Generated by tool/Generate; do not edit. </auto-generated> -->";

    // Every subdirectory of src/Clients is generator-owned; root files (other than reports) are hand-written and preserved.
    private static void CopyHandWrittenRootFiles(string output, string staging)
    {
        if (!Directory.Exists(output))
        {
            return;
        }
        foreach (var file in Directory.EnumerateFiles(output))
        {
            var name = Path.GetFileName(file);
            if (name is not (GeneratedReportFile or FailureReportFile))
            {
                File.Copy(file, Path.Join(staging, name), overwrite: false);
            }
        }
    }

    // One package per API version and domain; each compiles every area folder generated beneath it.
    private static async Task WriteProjectsAsync(string clientsRoot, IReadOnlyList<GenerationEntry> entries)
    {
        foreach (var project in entries.Select(entry => entry.ProjectPath).Distinct(StringComparer.Ordinal))
        {
            await WriteTextAsync(Path.Join(clientsRoot, project), $"{GeneratedHeader}\n<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        }

        foreach (var version in entries.GroupBy(entry => entry.Version, StringComparer.Ordinal))
        {
            var metaId = MetaPackageId(version.Key);
            var builder = new StringBuilder();
            builder.Append(GeneratedHeader).Append('\n');
            builder.Append("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n");
            foreach (var project in DomainProjects(version))
            {
                builder.Append("    <ProjectReference Include=\"")
                    .Append(ToMsBuildPath(Path.GetRelativePath(version.Key, project)))
                    .Append("\" />\n");
            }
            builder.Append("  </ItemGroup>\n</Project>\n");
            await WriteTextAsync(Path.Join(clientsRoot, version.Key, metaId + ".csproj"), builder.ToString());
        }
    }

    private static IEnumerable<string> DomainProjects(IEnumerable<GenerationEntry> entries) =>
        entries.Select(entry => entry.ProjectPath).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    internal static async Task WriteTraversalProjectAsync(string root, IReadOnlyList<GenerationEntry> entries)
    {
        var builder = new StringBuilder();
        builder.Append(GeneratedHeader).Append('\n');
        builder.Append("<!-- Builds every generated client. Pass -p:ClientApiVersion=V3 (etc.) to restrict to one API version. -->\n");
        builder.Append("<Project Sdk=\"").Append(TraversalSdk).Append("\">\n");
        foreach (var version in entries.GroupBy(entry => entry.Version, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            builder.Append("  <ItemGroup Condition=\"'$(ClientApiVersion)' == '' or '$(ClientApiVersion)' == '")
                .Append(version.Key).Append("'\">\n");
            foreach (var project in DomainProjects(version))
            {
                builder.Append("    <ProjectReference Include=\"")
                    .Append(ToMsBuildPath(Path.Join("..", "src", ClientsFolder, project)))
                    .Append("\" />\n");
            }
            var metaId = MetaPackageId(version.Key);
            builder.Append("    <ProjectReference Include=\"")
                .Append(ToMsBuildPath(Path.Join("..", "src", ClientsFolder, version.Key, metaId + ".csproj")))
                .Append("\" />\n  </ItemGroup>\n");
        }
        builder.Append("</Project>\n");

        var path = Path.Join(root, "build", "Clients.proj");
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        await WriteTextAsync(temporary, builder.ToString());
        File.Move(temporary, path, overwrite: true);
    }

    internal static string MetaPackageId(string version) => $"{PackagePrefix}.{version}";

    private static string ToMsBuildPath(string path) => path.Replace('/', '\\');

    private static async Task WriteTextAsync(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void PromoteStagingDirectory(string staging, string output, string backup)
    {
        var hadOutput = Directory.Exists(output);
        if (hadOutput)
        {
            try
            {
                Directory.Move(output, backup);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MirrorDirectoryWithBackup(staging, output, backup);
                return;
            }
        }

        try
        {
            Directory.Move(staging, output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (hadOutput)
            {
                Directory.Move(backup, output);
            }
            throw;
        }

        if (hadOutput)
        {
            Directory.Delete(backup, true);
        }
    }

    internal static void MirrorDirectoryWithBackup(string source, string destination, string backup)
    {
        var backupCleanable = true;
        try
        {
            MirrorDirectory(destination, backup);
            try
            {
                MirrorDirectory(source, destination);
            }
            catch
            {
                try
                {
                    MirrorDirectory(backup, destination);
                }
                catch
                {
                    backupCleanable = false;
                }
                throw;
            }
        }
        finally
        {
            if (backupCleanable && Directory.Exists(backup))
            {
                Directory.Delete(backup, true);
            }
        }
    }

    private static void MirrorDirectory(string source, string destination)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        Directory.CreateDirectory(destination);
        var expectedFiles = new HashSet<string>(comparer);
        foreach (var sourceFile in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, sourceFile);
            expectedFiles.Add(relative);
            var targetFile = Path.Join(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            File.Copy(sourceFile, targetFile, overwrite: true);
        }

        foreach (var existingFile in Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(destination, existingFile);
            if (!expectedFiles.Contains(relative))
            {
                File.Delete(existingFile);
            }
        }

        var expectedDirectories = Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories)
            .Select(dir => Path.GetRelativePath(source, dir))
            .ToHashSet(comparer);
        foreach (var existingDir in Directory.EnumerateDirectories(destination, "*", SearchOption.AllDirectories)
            .OrderByDescending(dir => dir.Length))
        {
            var relative = Path.GetRelativePath(destination, existingDir);
            if (!expectedDirectories.Contains(relative) && !Directory.EnumerateFileSystemEntries(existingDir).Any())
            {
                Directory.Delete(existingDir, false);
            }
        }
    }
}

internal sealed record GenerationEntry(
    string RelativePath, string OpenApi, string ClassName, string NamespaceName, string Group, string Name, string Version)
{
    internal string PackageId => $"{Generator.PackagePrefix}.{Version}.{Group}";
    internal string ProjectPath => Path.Join(Version, Group, PackageId + ".csproj");
    internal string Area => $"{Group}/{Name}";
}

internal sealed class HubSpotApiCatalog
{
    [JsonPropertyName("results")]
    public List<ApiResult>? Results { get; set; }
}

internal sealed class ApiResult
{
    [JsonPropertyName("name")]
    public required string Name { get; set; }

    [JsonPropertyName("group")]
    public required string Group { get; set; }

    [JsonPropertyName("versions")]
    public List<ApiVersion>? Versions { get; set; }
}

internal sealed class ApiVersion
{
    [JsonPropertyName("version")]
    public required string Version { get; set; }

    [JsonPropertyName("openApi")]
    public required string OpenApi { get; set; }
}
