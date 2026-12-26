using System.Collections.Concurrent;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Registry;

namespace DamianH.HubSpot.MockServer.Extensions;

public sealed class UiExtensionRegistry : ISnapshotParticipant
{
    private readonly Lock _lock = new();
    private readonly ObjectTypeRegistry _objectTypes;
    private readonly HubSpotSimulatorOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, UiExtensionApp> _apps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UiExtensionDefinition> _extensions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<ExtensionLogEntry> _logs = new();
    private const int MaxLogs = 500;
    private const int MaxSymlinkResolutionDepth = 40;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public UiExtensionRegistry(
        ObjectTypeRegistry objectTypes,
        HubSpotSimulatorOptions options,
        TimeProvider timeProvider)
    {
        _objectTypes = objectTypes;
        _options = options;
        _timeProvider = timeProvider;

        RegisterBuiltInDemoExtensions();

        if (!string.IsNullOrWhiteSpace(options.ExtensionsDirectory) && Directory.Exists(options.ExtensionsDirectory))
        {
            LoadFromDirectory(options.ExtensionsDirectory);
        }
    }

    public string SnapshotKey => "uiExtensions";

    public IReadOnlyList<UiExtensionApp> ListApps()
    {
        lock (_lock)
        {
            return _apps.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public UiExtensionApp? GetApp(string appId)
    {
        lock (_lock)
        {
            return _apps.GetValueOrDefault(appId);
        }
    }

    public IReadOnlyList<UiExtensionDefinition> ListExtensions(string? location = null, string? objectTypeId = null)
    {
        var canonical = string.IsNullOrWhiteSpace(objectTypeId)
            ? null
            : _objectTypes.ResolveOrFallback(objectTypeId);

        lock (_lock)
        {
            return _extensions.Values
                .Where(e => string.IsNullOrWhiteSpace(location) || string.Equals(e.Location, location, StringComparison.OrdinalIgnoreCase))
                .Where(e => canonical is null ||
                            e.ObjectTypes.Count == 0 ||
                            e.ObjectTypes.Contains("*", StringComparer.OrdinalIgnoreCase) ||
                            e.ObjectTypes.Contains(canonical, StringComparer.OrdinalIgnoreCase))
                .OrderBy(e => e.IsBuiltIn ? 1 : 0)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public UiExtensionDefinition? GetExtension(string appId, string uid)
    {
        lock (_lock)
        {
            return _extensions.GetValueOrDefault(ExtKey(appId, uid));
        }
    }

    public void RegisterApp(UiExtensionApp app)
    {
        lock (_lock)
        {
            _apps[app.AppId] = app;
        }
    }

    public void RegisterExtension(UiExtensionDefinition ext)
    {
        ext.ObjectTypes = ext.ObjectTypes
            .Select(NormalizeObjectType)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        lock (_lock)
        {
            if (!_apps.ContainsKey(ext.AppId))
            {
                _apps[ext.AppId] = new UiExtensionApp
                {
                    AppId = ext.AppId,
                    Uid = ext.AppId,
                    Name = ext.AppId
                };
            }

            _extensions[ExtKey(ext.AppId, ext.Uid)] = ext;
        }
    }

    public bool RemoveApp(string appId)
    {
        lock (_lock)
        {
            var removed = _apps.Remove(appId);
            foreach (var key in _extensions.Keys.Where(k => k.StartsWith($"{appId}:", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _extensions.Remove(key);
                removed = true;
            }
            return removed;
        }
    }

    public string? GetExtensionSource(string appId, string uid)
    {
        var ext = GetExtension(appId, uid);
        if (ext is null) return null;

        if (!string.IsNullOrWhiteSpace(ext.EntrypointFilePath) &&
            TryResolveFileWithinConfiguredExtensionsDirectory(ext.EntrypointFilePath, out var resolvedPath) &&
            File.Exists(resolvedPath))
        {
            return File.ReadAllText(resolvedPath);
        }

        return ext.InlineScript;
    }

    public bool IsFileWithinConfiguredExtensionsDirectory(string? filePath) =>
        TryResolveFileWithinConfiguredExtensionsDirectory(filePath, out _);

    public bool TryResolveFileWithinConfiguredExtensionsDirectory(string? filePath, out string resolvedFilePath)
    {
        resolvedFilePath = string.Empty;
        if (string.IsNullOrWhiteSpace(_options.ExtensionsDirectory) || string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        return TryResolvePathWithinDirectory(filePath, _options.ExtensionsDirectory, allowExactDirectoryMatch: false, out resolvedFilePath);
    }

    public bool IsDirectoryWithinConfiguredExtensionsDirectory(string? directoryPath) =>
        TryResolveDirectoryWithinConfiguredExtensionsDirectory(directoryPath, out _);

    public bool TryResolveDirectoryWithinConfiguredExtensionsDirectory(string? directoryPath, out string resolvedDirectoryPath)
    {
        resolvedDirectoryPath = string.Empty;
        if (string.IsNullOrWhiteSpace(_options.ExtensionsDirectory) || string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        return TryResolvePathWithinDirectory(directoryPath, _options.ExtensionsDirectory, allowExactDirectoryMatch: true, out resolvedDirectoryPath);
    }

    private static bool TryResolvePathWithinDirectory(
        string candidatePath,
        string rootDirectory,
        bool allowExactDirectoryMatch,
        out string resolvedCandidatePath)
    {
        resolvedCandidatePath = string.Empty;
        try
        {
            if (!TryResolvePhysicalPath(rootDirectory, out var rootPhysical) ||
                !TryResolvePhysicalPath(candidatePath, out var candidatePhysical))
            {
                return false;
            }

            if (allowExactDirectoryMatch && string.Equals(candidatePhysical, rootPhysical, PathComparison))
            {
                resolvedCandidatePath = candidatePhysical;
                return true;
            }

            var rootPrefix = rootPhysical.EndsWith(Path.DirectorySeparatorChar)
                ? rootPhysical
                : rootPhysical + Path.DirectorySeparatorChar;

            if (candidatePhysical.StartsWith(rootPrefix, PathComparison))
            {
                resolvedCandidatePath = candidatePhysical;
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryResolvePhysicalPath(string path, out string physicalPath)
    {
        physicalPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            var currentPath = Path.GetFullPath(path);
            var depth = 0;

            while (true)
            {
                var root = Path.GetPathRoot(currentPath);
                if (string.IsNullOrEmpty(root))
                {
                    return false;
                }

                var relative = currentPath[root.Length..];
                var segments = relative.Split(
                    [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                    StringSplitOptions.RemoveEmptyEntries);

                var built = root;
                var redirected = false;

                for (var i = 0; i < segments.Length; i++)
                {
                    built = Path.Combine(built, segments[i]);

                    var linkTarget = ResolveSingleLinkTarget(built);
                    if (linkTarget is null)
                    {
                        continue;
                    }

                    if (++depth > MaxSymlinkResolutionDepth)
                    {
                        return false;
                    }

                    var targetPath = Path.IsPathFullyQualified(linkTarget)
                        ? linkTarget
                        : Path.Combine(Path.GetDirectoryName(built) ?? root, linkTarget);

                    if (i + 1 < segments.Length)
                    {
                        var remaining = Path.Combine(segments[(i + 1)..]);
                        targetPath = Path.Combine(targetPath, remaining);
                    }

                    currentPath = Path.GetFullPath(targetPath);
                    redirected = true;
                    break;
                }

                if (!redirected)
                {
                    physicalPath = TrimTrailingSeparators(currentPath);
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolveSingleLinkTarget(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                return File.ResolveLinkTarget(path, returnFinalTarget: false)?.FullName;
            }

            if (Directory.Exists(path))
            {
                return Directory.ResolveLinkTarget(path, returnFinalTarget: false)?.FullName;
            }

            // Dangling symlink (target does not exist): Exists() returns false, so inspect LinkTarget directly.
            var fileInfo = new FileInfo(path);
            if (!string.IsNullOrEmpty(fileInfo.LinkTarget))
            {
                return fileInfo.LinkTarget;
            }

            var dirInfo = new DirectoryInfo(path);
            if (!string.IsNullOrEmpty(dirInfo.LinkTarget))
            {
                return dirInfo.LinkTarget;
            }

            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static string TrimTrailingSeparators(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrEmpty(root) && string.Equals(fullPath, root, PathComparison))
        {
            return fullPath;
        }

        return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static List<string> EnumerateManifestFilesWithinRoot(string resolvedRoot)
    {
        var results = new List<string>();
        var visitedDirs = new HashSet<string>(PathComparer) { resolvedRoot };
        var queue = new Queue<string>();
        queue.Enqueue(resolvedRoot);

        while (queue.Count > 0)
        {
            var currentDir = queue.Dequeue();

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(currentDir, "*-hsmeta.json", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                if (TryResolvePathWithinDirectory(file, resolvedRoot, allowExactDirectoryMatch: false, out var resolvedFile))
                {
                    results.Add(resolvedFile);
                }
            }

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(currentDir, "*", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                continue;
            }

            foreach (var subDir in subDirs)
            {
                if (TryResolvePathWithinDirectory(subDir, resolvedRoot, allowExactDirectoryMatch: false, out var resolvedSubDir) &&
                    visitedDirs.Add(resolvedSubDir))
                {
                    queue.Enqueue(resolvedSubDir);
                }
            }
        }

        return results;
    }

    public int LoadFromDirectory(string directoryPath)
    {
        if (!TryResolvePhysicalPath(directoryPath, out var resolvedRoot) || !Directory.Exists(resolvedRoot))
        {
            return 0;
        }

        var loaded = 0;
        var metaFiles = EnumerateManifestFilesWithinRoot(resolvedRoot);

        // Pass 1: discover app-hsmeta.json files
        var appsByDir = new Dictionary<string, UiExtensionApp>(PathComparer);
        foreach (var file in metaFiles.Where(f => Path.GetFileName(f).Equals("app-hsmeta.json", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (!TryResolvePathWithinDirectory(file, resolvedRoot, allowExactDirectoryMatch: false, out var resolvedManifest))
                {
                    continue;
                }

                using var doc = JsonDocument.Parse(File.ReadAllText(resolvedManifest));
                var root = doc.RootElement;
                var uid = root.TryGetProperty("uid", out var u) ? u.GetString() ?? Path.GetFileName(Path.GetDirectoryName(resolvedManifest)!) : "local-app";
                var cfg = root.TryGetProperty("config", out var c) ? c : root;
                var name = cfg.TryGetProperty("name", out var n) ? n.GetString() ?? uid : uid;

                var permittedFetch = new List<string>();
                var permittedIframe = new List<string>();
                if (cfg.TryGetProperty("permittedUrls", out var pu))
                {
                    if (pu.TryGetProperty("fetch", out var fArr) && fArr.ValueKind == JsonValueKind.Array)
                        permittedFetch.AddRange(fArr.EnumerateArray().Select(x => x.GetString()!).Where(x => !string.IsNullOrWhiteSpace(x)));
                    if (pu.TryGetProperty("iframe", out var iArr) && iArr.ValueKind == JsonValueKind.Array)
                        permittedIframe.AddRange(iArr.EnumerateArray().Select(x => x.GetString()!).Where(x => !string.IsNullOrWhiteSpace(x)));
                }

                var app = new UiExtensionApp
                {
                    AppId = uid,
                    Uid = uid,
                    Name = name,
                    PermittedFetchUrls = permittedFetch,
                    PermittedIframeUrls = permittedIframe,
                    AllowLocalhostFetch = true,
                    IsBuiltIn = false
                };

                RegisterApp(app);
                appsByDir[Path.GetDirectoryName(resolvedManifest)!] = app;
            }
            catch
            {
                // Ignore malformed manifest files during scan
            }
        }

        // Pass 2: discover card / settings / home *-hsmeta.json files
        foreach (var file in metaFiles.Where(f => !Path.GetFileName(f).Equals("app-hsmeta.json", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (!TryResolvePathWithinDirectory(file, resolvedRoot, allowExactDirectoryMatch: false, out var resolvedManifest))
                {
                    continue;
                }

                using var doc = JsonDocument.Parse(File.ReadAllText(resolvedManifest));
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "card" : "card";
                var uid = root.TryGetProperty("uid", out var u) ? u.GetString() ?? Path.GetFileNameWithoutExtension(resolvedManifest) : Path.GetFileNameWithoutExtension(resolvedManifest);
                var cfg = root.TryGetProperty("config", out var c) ? c : root;

                var name = cfg.TryGetProperty("name", out var n) ? n.GetString() ?? uid : uid;
                var desc = cfg.TryGetProperty("description", out var d) ? d.GetString() ?? string.Empty : string.Empty;
                var location = cfg.TryGetProperty("location", out var l) ? l.GetString() ?? DefaultLocationForType(type) : DefaultLocationForType(type);
                var entrypointRel = cfg.TryGetProperty("entrypoint", out var ep) ? ep.GetString() : null;

                var objectTypes = new List<string>();
                if (cfg.TryGetProperty("objectTypes", out var otEl) && otEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in otEl.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
                            objectTypes.Add(s);
                        else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("name", out var otName) && otName.GetString() is { } sn)
                            objectTypes.Add(sn);
                    }
                }

                var fileDir = Path.GetDirectoryName(resolvedManifest)!;
                var app = FindParentApp(fileDir, appsByDir) ?? new UiExtensionApp
                {
                    AppId = "local-extensions",
                    Uid = "local-extensions",
                    Name = "Local Extensions"
                };
                RegisterApp(app);

                string? resolvedEntrypoint = null;
                if (!string.IsNullOrWhiteSpace(entrypointRel))
                {
                    var candidate = Path.GetFullPath(Path.Combine(fileDir, entrypointRel));
                    if (TryResolvePathWithinDirectory(candidate, resolvedRoot, allowExactDirectoryMatch: false, out var resolvedCandidate) &&
                        File.Exists(resolvedCandidate))
                    {
                        resolvedEntrypoint = resolvedCandidate;
                    }
                    else
                    {
                        // Also check parent app directory
                        var alt = Path.GetFullPath(Path.Combine(resolvedRoot, entrypointRel.TrimStart('/', '\\')));
                        if (TryResolvePathWithinDirectory(alt, resolvedRoot, allowExactDirectoryMatch: false, out var resolvedAlt) &&
                            File.Exists(resolvedAlt))
                        {
                            resolvedEntrypoint = resolvedAlt;
                        }
                    }
                }

                RegisterExtension(new UiExtensionDefinition
                {
                    AppId = app.AppId,
                    Uid = uid,
                    Name = name,
                    Description = desc,
                    Location = location,
                    ObjectTypes = objectTypes,
                    EntrypointFilePath = resolvedEntrypoint,
                    IsBuiltIn = false
                });
                loaded++;
            }
            catch
            {
                // Ignore malformed manifest files during scan
            }
        }

        return loaded;
    }

    public void AddLog(ExtensionLogEntry entry)
    {
        _logs.Enqueue(entry);
        while (_logs.Count > MaxLogs && _logs.TryDequeue(out _)) { }
    }

    public IReadOnlyList<ExtensionLogEntry> GetLogs(int limit = 100) =>
        _logs.Reverse().Take(Math.Clamp(limit, 1, MaxLogs)).ToList();

    public void ClearLogs()
    {
        while (_logs.TryDequeue(out _)) { }
    }

    public string NormalizeObjectType(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "*") return "*";
        var upper = raw.Trim().ToUpperInvariant();
        return upper switch
        {
            "CONTACT" or "CONTACTS" => "0-1",
            "COMPANY" or "COMPANIES" => "0-2",
            "DEAL" or "DEALS" => "0-3",
            "TICKET" or "TICKETS" => "0-5",
            "LINE_ITEM" or "LINE_ITEMS" => "0-8",
            "PRODUCT" or "PRODUCTS" => "0-7",
            "QUOTE" or "QUOTES" => "0-14",
            _ => _objectTypes.ResolveOrFallback(raw)
        };
    }

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            return JsonSerializer.SerializeToElement(new
            {
                apps = _apps.Values.Where(a => !a.IsBuiltIn).ToList(),
                extensions = _extensions.Values.Where(e => !e.IsBuiltIn).ToList()
            });
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        lock (_lock)
        {
            Reset();
            if (state.TryGetProperty("apps", out var appsEl) && appsEl.ValueKind == JsonValueKind.Array)
            {
                var apps = JsonSerializer.Deserialize<List<UiExtensionApp>>(appsEl.GetRawText()) ?? [];
                foreach (var app in apps) RegisterApp(app);
            }
            if (state.TryGetProperty("extensions", out var extEl) && extEl.ValueKind == JsonValueKind.Array)
            {
                var exts = JsonSerializer.Deserialize<List<UiExtensionDefinition>>(extEl.GetRawText()) ?? [];
                foreach (var ext in exts)
                {
                    if (TryResolveFileWithinConfiguredExtensionsDirectory(ext.EntrypointFilePath, out var resolvedPath))
                    {
                        ext.EntrypointFilePath = resolvedPath;
                    }
                    else
                    {
                        ext.EntrypointFilePath = null;
                    }
                    RegisterExtension(ext);
                }
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _apps.Clear();
            _extensions.Clear();
            ClearLogs();
            RegisterBuiltInDemoExtensions();

            if (!string.IsNullOrWhiteSpace(_options.ExtensionsDirectory) && Directory.Exists(_options.ExtensionsDirectory))
            {
                LoadFromDirectory(_options.ExtensionsDirectory);
            }
        }
    }

    private static string ExtKey(string appId, string uid) => $"{appId}:{uid}";

    private static string DefaultLocationForType(string type) => type.ToLowerInvariant() switch
    {
        "settings" => "settings",
        "home" or "page" => "home.page",
        _ => "crm.record.tab"
    };

    private static UiExtensionApp? FindParentApp(string dir, Dictionary<string, UiExtensionApp> appsByDir)
    {
        var current = new DirectoryInfo(dir);
        while (current is not null)
        {
            if (appsByDir.TryGetValue(current.FullName, out var app)) return app;
            current = current.Parent;
        }
        return appsByDir.Values.FirstOrDefault();
    }

    private void RegisterBuiltInDemoExtensions()
    {
        RegisterApp(new UiExtensionApp
        {
            AppId = "sim-demo-app",
            Uid = "sim-demo-app",
            Name = "Simulator Insights",
            ClientSecret = "sim-demo-app-secret",
            PermittedFetchUrls = ["https://api.example.com"],
            PermittedIframeUrls = ["https://example.com"],
            AllowLocalhostFetch = true,
            IsBuiltIn = true
        });

        RegisterExtension(new UiExtensionDefinition
        {
            AppId = "sim-demo-app",
            Uid = "record-insights-card",
            Name = "Simulator Insights (UI Extension v1)",
            Description = "Built-in @hubspot/ui-extensions Web Worker card showcasing native Canvas components, hooks, and actions.",
            Location = "crm.record.tab",
            ObjectTypes = ["0-1", "0-2", "0-3", "0-5"],
            IsBuiltIn = true,
            InlineScript = """
                hubspot.extend(({ context, actions, logger }) => {
                    const objId = context.crm?.objectId ?? 'unknown';
                    const objTypeId = context.crm?.objectTypeId ?? '0-1';
                    const props = context.crm?.properties ?? {};
                    const amount = Number(props.amount || props.annualrevenue || 0);
                    const score = amount > 50000 ? 92 : amount > 10000 ? 78 : 64;

                    return h('Tile', {}, [
                        h('Flex', { direction: 'column', gap: 'sm' }, [
                            h('Flex', { direction: 'row', justify: 'between', align: 'center' }, [
                                h('Heading', {}, ['Simulator Insights · Web Worker Sandbox']),
                                h('StatusTag', { variant: score >= 80 ? 'success' : 'info' }, [`Health ${score}/100`])
                            ]),
                            h('Text', { format: { fontWeight: 'regular' } }, [
                                `Running isolated in a Web Worker for ${objTypeId} #${objId} (Portal ${context.portal.id}). No DOM or direct network access.`
                            ]),
                            h('Statistics', {
                                items: [
                                    { label: 'Record ID', number: String(objId), description: `Object ${objTypeId}` },
                                    { label: 'Health Score', number: `${score}%`, description: 'Worker-computed' },
                                    { label: 'Properties Loaded', number: String(Object.keys(props).length), description: 'From context' }
                                ]
                            }),
                            h('CrmPropertyList', {
                                properties: objTypeId === '0-3'
                                    ? ['dealname', 'dealstage', 'amount', 'pipeline']
                                    : objTypeId === '0-2'
                                        ? ['name', 'domain', 'industry', 'annualrevenue']
                                        : objTypeId === '0-5'
                                            ? ['subject', 'hs_pipeline_stage', 'hs_ticket_priority']
                                            : ['firstname', 'lastname', 'email', 'lifecyclestage']
                            }),
                            h('Divider', {}),
                            h('Flex', { direction: 'row', gap: 'sm' }, [
                                h('Button', {
                                    variant: 'primary',
                                    onClick: async () => {
                                        logger.info(`Triggered insights refresh for ${objTypeId}/${objId}`);
                                        await actions.refreshObjectProperties();
                                        actions.addAlert({
                                            type: 'success',
                                            title: 'Insights Refreshed',
                                            message: `Web Worker refreshed properties for record #${objId}.`
                                        });
                                    }
                                }, ['Refresh Record Properties']),
                                h('Button', {
                                    variant: 'secondary',
                                    onClick: () => {
                                        actions.openIframeModal({
                                            uri: 'https://example.com',
                                            title: 'External Modal Preview (openIframeModal)',
                                            width: 640,
                                            height: 360
                                        });
                                    }
                                }, ['Test Iframe Modal'])
                            ])
                        ])
                    ]);
                });
                """
        });

        RegisterExtension(new UiExtensionDefinition
        {
            AppId = "sim-demo-app",
            Uid = "quick-context-sidebar",
            Name = "Quick Context (Sidebar Extension)",
            Description = "Built-in right-sidebar / Help Desk extension demonstrating Tier-1 components.",
            Location = "crm.record.sidebar",
            ObjectTypes = ["0-1", "0-2", "0-3", "0-5"],
            IsBuiltIn = true,
            InlineScript = """
                hubspot.extend(({ context, actions }) => {
                    const objId = context.crm?.objectId ?? '—';
                    const objTypeId = context.crm?.objectTypeId ?? '0-1';
                    return h('Flex', { direction: 'column', gap: 'sm' }, [
                        h('Flex', { direction: 'row', justify: 'between', align: 'center' }, [
                            h('StatusTag', { variant: 'success' }, ['Worker Connected']),
                            h('Tag', {}, [`${objTypeId}/${objId}`])
                        ]),
                        h('DescriptionList', {
                            items: [
                                { label: 'App ID', value: context.extension.appId },
                                { label: 'Location', value: context.location },
                                { label: 'User', value: context.user.email }
                            ]
                        }),
                        h('Button', {
                            variant: 'secondary',
                            size: 'xs',
                            onClick: () => {
                                actions.copyTextToClipboard(`${objTypeId}:${objId}`);
                                actions.addAlert({ type: 'info', title: 'Copied', message: `Copied ${objTypeId}:${objId}` });
                            }
                        }, ['Copy Record Key'])
                    ]);
                });
                """
        });

        RegisterExtension(new UiExtensionDefinition
        {
            AppId = "sim-demo-app",
            Uid = "sim-demo-home",
            Name = "Simulator Insights Home",
            Description = "Sample App Home Page rendered via Web Worker UI Extensions.",
            Location = "home.page",
            ObjectTypes = [],
            IsBuiltIn = true,
            InlineScript = """
                hubspot.extend(({ context, actions }) => {
                    return h('Flex', { direction: 'column', gap: 'md' }, [
                        h('Tile', {}, [
                            h('Heading', {}, ['Simulator Insights — App Home Page']),
                            h('Text', {}, ['This full-page view is rendered by an isolated Web Worker extension using HubSpot Canvas components.']),
                            h('Alert', { variant: 'info', title: 'How to load your own HubSpot UI Extensions' }, [
                                'Start the simulator with --extensions ./path/to/src/app (containing app-hsmeta.json and *-hsmeta.json) or POST to /_sim/extensions.'
                            ]),
                            h('Flex', { direction: 'row', gap: 'sm' }, [
                                h('Button', {
                                    variant: 'primary',
                                    onClick: () => actions.addAlert({ type: 'success', title: 'Hello from App Home', message: `Portal ${context.portal.id} is running!` })
                                }, ['Trigger Toast Alert'])
                            ])
                        ])
                    ]);
                });
                """
        });
    }
}
