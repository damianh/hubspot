namespace DamianH.HubSpot.MockServer.Webhooks;

internal abstract record WebhookEvent(string ObjectType, string ObjectId, DateTimeOffset OccurredAt, string? CorrelationId = null);

internal sealed record ObjectCreatedEvent(
    string ObjectType,
    string ObjectId,
    DateTimeOffset OccurredAt,
    IReadOnlyDictionary<string, string?> Properties,
    string? CorrelationId = null)
    : WebhookEvent(ObjectType, ObjectId, OccurredAt, CorrelationId);

internal sealed record ObjectPropertyChangedEvent(
    string ObjectType,
    string ObjectId,
    DateTimeOffset OccurredAt,
    string PropertyName,
    string? OldValue,
    string? NewValue,
    string? CorrelationId = null)
    : WebhookEvent(ObjectType, ObjectId, OccurredAt, CorrelationId);

internal sealed record ObjectDeletedEvent(
    string ObjectType,
    string ObjectId,
    DateTimeOffset OccurredAt,
    string? CorrelationId = null)
    : WebhookEvent(ObjectType, ObjectId, OccurredAt, CorrelationId);
