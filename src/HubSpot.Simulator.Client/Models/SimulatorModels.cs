using System.Text.Json;

namespace DamianH.HubSpot.Simulator.Client.Models;

public sealed class UiMetadataResponse
{
    public long PortalId { get; set; }
    public string PortalTimezone { get; set; } = "UTC";
    public string DataHostingLocation { get; set; } = "na1";
    public bool StrictValidation { get; set; }
    public ClockState Clock { get; set; } = new();
    public List<ObjectTypeMeta> ObjectTypes { get; set; } = [];
    public List<OwnerDto> Owners { get; set; } = [];
    public List<ListSummaryDto> Lists { get; set; } = [];
    public List<WorkflowDto> Workflows { get; set; } = [];
    public int ListCount => Lists.Count;
    public int WorkflowCount => Workflows.Count;
    public RateLimitConfigDto RateLimit { get; set; } = new();
    public List<FaultRuleDto> Faults { get; set; } = [];
    public List<FaultRuleDto> FaultRules => Faults;
    public List<SeedInfoDto> Seeds { get; set; } = [];
    public List<UiExtensionMeta> Extensions { get; set; } = [];
}

public sealed class ClockState
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
    public bool IsFrozen { get; set; }
}

public sealed class ObjectTypeMeta
{
    public string ObjectTypeId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string SingularLabel { get; set; } = string.Empty;
    public string PluralLabel { get; set; } = string.Empty;
    public string RouteSegment { get; set; } = string.Empty;
    public bool IsCustom { get; set; }
    public string? PrimaryDisplayProperty { get; set; }
    public List<string> SecondaryDisplayProperties { get; set; } = [];
    public List<string> RequiredProperties { get; set; } = [];
    public List<string> SearchableProperties { get; set; } = [];
    public bool SupportsPipelines { get; set; }
    public string? PipelinePropertyName { get; set; }
    public string? StagePropertyName { get; set; }
    public int RecordCount { get; set; }
    public List<PropertyMeta> Properties { get; set; } = [];
    public List<PipelineMeta> Pipelines { get; set; } = [];
}

public sealed class PropertyMeta
{
    public string Name { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Type { get; set; } = "string";
    public string FieldType { get; set; } = "text";
    public string GroupName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool Calculated { get; set; }
    public string? CalculationFormula { get; set; }
    public bool ReadOnlyValue { get; set; }
    public List<PropertyOptionMeta> Options { get; set; } = [];
}

public sealed class PropertyOptionMeta
{
    public string Label { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
}

public sealed class PipelineMeta
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
    public List<PipelineStageMeta> Stages { get; set; } = [];
}

public sealed class PipelineStageMeta
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
    public Dictionary<string, string>? Metadata { get; set; }
}

public sealed class OwnerDto
{
    public string Id { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string FullName => $"{FirstName} {LastName}".Trim();
}

public sealed class CrmRecordDto
{
    public string Id { get; set; } = string.Empty;
    public Dictionary<string, string?> Properties { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<PropertyVersionDto>>? PropertiesWithHistory { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public bool Archived { get; set; }
}

public sealed class PropertyVersionDto
{
    public string? Value { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    public string SourceType { get; set; } = string.Empty;
    public string? SourceId { get; set; }
}

public sealed class CrmListResponse
{
    public int Total { get; set; }
    public List<CrmRecordDto> Results { get; set; } = [];
    public PagingDto? Paging { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? Error { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public int? StatusCode { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool IsError => !string.IsNullOrEmpty(Error);
}

public sealed class CrmRecordResponse
{
    public CrmRecordDto? Record { get; set; }
    public int? StatusCode { get; set; }
    public string? Error { get; set; }
    public bool IsNotFound => StatusCode == 404;
    public bool IsError => !string.IsNullOrEmpty(Error) && !IsNotFound;
    public bool IsSuccess => Record is not null && !IsError && !IsNotFound;
}

public sealed class PagingDto
{
    public PagingNextDto? Next { get; set; }
}

public sealed class PagingNextDto
{
    public string? After { get; set; }
}

public sealed class AssociationV4ResultDto
{
    public string ToObjectId { get; set; } = string.Empty;
    public List<AssociationTypeTagDto> AssociationTypes { get; set; } = [];
}

public sealed class AssociationTypeTagDto
{
    public string Category { get; set; } = "HUBSPOT_DEFINED";
    public int TypeId { get; set; }
    public string? Label { get; set; }
}

public sealed class SimFilterCondition
{
    public string PropertyName { get; set; } = string.Empty;
    public string Operator { get; set; } = "EQ";
    public string Value { get; set; } = string.Empty;
    public List<string>? Values { get; set; }
}

public sealed class ChangeAttributionDto
{
    public string SourceType { get; set; } = string.Empty;
    public string? SourceId { get; set; }
    public string? SourceLabel { get; set; }
}

public sealed class DomainEventDto
{
    public string EventId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string? ObjectTypeId { get; set; }
    public string? RecordId { get; set; }
    public ChangeAttributionDto? Attribution { get; set; }
    public Dictionary<string, string?>? Data { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public string? CausationId { get; set; }
    public int Depth { get; set; }
    public DateTimeOffset OccurredAt { get; set; }

    public string? ObjectId => RecordId;
    public string? PropertyName => Data?.GetValueOrDefault("propertyName");
    public string? SourceType => Attribution?.SourceType;
}

public sealed class WebhookDeliveryDto
{
    public string DeliveryId { get; set; } = string.Empty;
    public string AppId { get; set; } = string.Empty;
    public string TargetUrl { get; set; } = string.Empty;
    public string RequestBody { get; set; } = string.Empty;
    public Dictionary<string, string> RequestHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int AttemptNumber { get; set; }
    public int? StatusCode { get; set; }
    public string? ResponseBody { get; set; }
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    public string? CorrelationId { get; set; }
}

public sealed class OutboxEmailDto
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string? EmailId { get; set; }
    public string? To { get; set; }
    public string? From { get; set; }
    public string? Subject { get; set; }
    public string? StatusId { get; set; }
    public JsonElement? Payload { get; set; }
    public DateTimeOffset SentAt { get; set; }
    public string? CorrelationId { get; set; }
}

public sealed class OutboxTimelineDto
{
    public string Id { get; set; } = string.Empty;
    public string EventTemplateId { get; set; } = string.Empty;
    public string? ObjectId { get; set; }
    public string? Email { get; set; }
    public Dictionary<string, string>? Tokens { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string? CorrelationId { get; set; }
}

public sealed class RateLimitConfigDto
{
    public bool Enabled { get; set; }
    public int BurstLimit { get; set; } = 100;
    public int BurstWindowMs { get; set; } = 10000;
    public int DailyLimit { get; set; } = 250000;
}

public sealed class FaultRuleDto
{
    public string Id { get; set; } = string.Empty;
    public string PathPattern { get; set; } = "*";
    public string? Method { get; set; }
    public int? StatusCode { get; set; }
    public int LatencyMs { get; set; }
    public string? ErrorMessage { get; set; }
    public int? RemainingCount { get; set; }
    public bool Enabled { get; set; } = true;
}

public sealed class SeedInfoDto
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public sealed class QueryFilterDto
{
    public string PropertyName { get; set; } = string.Empty;
    public string Operator { get; set; } = "EQ";
    public string? Value { get; set; }
    public string? HighValue { get; set; }
    public List<string>? Values { get; set; }
}

public sealed class QueryFilterGroupDto
{
    public List<QueryFilterDto> Filters { get; set; } = [];
}

public sealed class WorkflowDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ObjectTypeId { get; set; } = "0-1";
    public bool Enabled { get; set; } = true;
    public bool AllowReEnrollment { get; set; }
    public WorkflowTriggerDto Trigger { get; set; } = new();
    public List<WorkflowActionDto> Actions { get; set; } = [];
}

public sealed class WorkflowTriggerDto
{
    public List<string> EventTypes { get; set; } = ["record.created", "record.propertyChanged"];
    public List<QueryFilterGroupDto> FilterGroups { get; set; } = [];
}

public sealed class WorkflowActionDto
{
    public string Type { get; set; } = "SET_PROPERTY";
    public string? PropertyName { get; set; }
    public string? Value { get; set; }
    public decimal? Amount { get; set; }
    public string? TargetObjectType { get; set; }
    public Dictionary<string, string?>? Properties { get; set; }
    public bool AssociateWithEnrolled { get; set; } = true;
    public string? ListId { get; set; }
    public string? WebhookUrl { get; set; }
    public string? EmailId { get; set; }
    public string? Subject { get; set; }
    public string? ToProperty { get; set; }
    public int DelaySeconds { get; set; }
    public List<QueryFilterGroupDto>? BranchFilterGroups { get; set; }
    public List<WorkflowActionDto>? ThenActions { get; set; }
    public List<WorkflowActionDto>? ElseActions { get; set; }
}

public sealed class WorkflowExecutionDto
{
    public string ExecutionId { get; set; } = string.Empty;
    public string WorkflowId { get; set; } = string.Empty;
    public string WorkflowName { get; set; } = string.Empty;
    public string ObjectTypeId { get; set; } = string.Empty;
    public string RecordId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int CurrentStepIndex { get; set; }
    public DateTimeOffset? ResumeAt { get; set; }
    public List<string> StepsExecuted { get; set; } = [];
    public string? Error { get; set; }
    public string? CorrelationId { get; set; }
    public int Depth { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class ListSummaryDto
{
    public string ListId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ObjectTypeId { get; set; } = "0-1";
    public string ProcessingType { get; set; } = "MANUAL";
    public int Size { get; set; }
}

public sealed class ToastMessage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string? Title { get; init; }
    public string Message { get; init; } = string.Empty;
    public string Type { get; init; } = "info";
}

public sealed class UiExtensionMeta
{
    public string AppId { get; set; } = string.Empty;
    public string Uid { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public List<string> ObjectTypes { get; set; } = [];
    public bool IsBuiltIn { get; set; }
    public List<string> PermittedIframeUrls { get; set; } = [];
    public string BundleUrl { get; set; } = string.Empty;
}

public sealed class ExtensionLogDto
{
    public string Id { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; }
    public string AppId { get; set; } = string.Empty;
    public string? ExtensionUid { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Level { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? Method { get; set; }
    public string? TargetUrl { get; set; }
    public int? StatusCode { get; set; }
    public long? DurationMs { get; set; }
    public string? ErrorSource { get; set; }
}

public sealed class LegacyCardResultDto
{
    public string AppId { get; set; } = string.Empty;
    public string CardId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int Status { get; set; }
    public bool Ok { get; set; }
    public JsonElement? Data { get; set; }
    public string? Error { get; set; }
}

public sealed class IframeModalState
{
    public string Title { get; set; } = "External Modal";
    public string Uri { get; set; } = string.Empty;
    public int Width { get; set; } = 720;
    public int Height { get; set; } = 480;
}
