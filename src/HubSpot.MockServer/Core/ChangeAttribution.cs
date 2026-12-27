using Microsoft.AspNetCore.Http;

namespace DamianH.HubSpot.MockServer.Core;

public sealed record ChangeAttribution(
    string SourceType,
    string SourceId,
    string SourceLabel,
    int UpdatedByUserId = 0)
{
    public const string SourceHeader = "X-HubSpot-Sim-Source";
    public const string SourceIdHeader = "X-HubSpot-Sim-Source-Id";

    public static ChangeAttribution Api { get; } = new("API", "api", "API");
    public static ChangeAttribution CrmUi { get; } = new("CRM_UI", "crm-ui", "CRM UI", 101);
    public static ChangeAttribution Workflow { get; } = new("WORKFLOW", "workflow", "Workflow");
    public static ChangeAttribution Calculated { get; } = new("CALCULATED", "calculated", "Calculated Property");
    public static ChangeAttribution Merge { get; } = new("MERGE", "merge", "Record Merge");
    public static ChangeAttribution Import { get; } = new("IMPORT", "import", "Import");
    public static ChangeAttribution Seed { get; } = new("SEED", "seed", "Simulator Seed");

    public static ChangeAttribution FromHttpContext(HttpContext? context)
    {
        if (context is null)
        {
            return Api;
        }

        var sourceType = context.Request.Headers[SourceHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(sourceType))
        {
            return Api;
        }

        var normalized = sourceType.Trim().ToUpperInvariant();
        var sourceId = context.Request.Headers[SourceIdHeader].FirstOrDefault();

        return normalized switch
        {
            "CRM_UI" => new ChangeAttribution("CRM_UI", sourceId ?? "crm-ui", "CRM UI", 101),
            "WORKFLOW" => new ChangeAttribution("WORKFLOW", sourceId ?? "workflow", "Workflow"),
            "IMPORT" => new ChangeAttribution("IMPORT", sourceId ?? "import", "Import"),
            "SEED" => new ChangeAttribution("SEED", sourceId ?? "seed", "Simulator Seed"),
            _ => new ChangeAttribution(normalized, sourceId ?? normalized.ToLowerInvariant(), normalized)
        };
    }
}
