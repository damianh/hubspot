namespace DamianH.HubSpot.MockServer.Extensions;

public sealed class UiExtensionApp
{
    public required string AppId { get; set; }
    public string Uid { get; set; } = string.Empty;
    public required string Name { get; set; }
    public string ClientSecret { get; set; } = "sim-extension-secret";
    public List<string> PermittedFetchUrls { get; set; } = [];
    public List<string> PermittedIframeUrls { get; set; } = [];
    public bool AllowLocalhostFetch { get; set; } = true;
    public bool IsBuiltIn { get; set; }
}

public sealed class UiExtensionDefinition
{
    public required string AppId { get; set; }
    public required string Uid { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = string.Empty;
    public required string Location { get; set; }
    public List<string> ObjectTypes { get; set; } = [];
    public string? EntrypointFilePath { get; set; }
    public string? InlineScript { get; set; }
    public bool IsBuiltIn { get; set; }
}

public sealed class ExtensionLogEntry
{
    public required string Id { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required string AppId { get; init; }
    public string? ExtensionUid { get; init; }
    public required string Kind { get; init; }
    public required string Level { get; init; }
    public required string Message { get; init; }
    public string? Method { get; init; }
    public string? TargetUrl { get; init; }
    public int? StatusCode { get; init; }
    public long? DurationMs { get; init; }
    public string? ErrorSource { get; init; }
}

public sealed class ExtensionProxyRequest
{
    public required string AppId { get; set; }
    public string? ExtensionUid { get; set; }
    public required string Url { get; set; }
    public string Method { get; set; } = "GET";
    public Dictionary<string, string>? Headers { get; set; }
    public string? Body { get; set; }
    public int? TimeoutMs { get; set; }
    public string? UserId { get; set; }
    public string? UserEmail { get; set; }
}

public sealed class ExtensionProxyResponse
{
    public int Status { get; init; }
    public bool Ok { get; init; }
    public string? Body { get; init; }
    public string? Error { get; init; }
    public string? ErrorSource { get; init; }
}
