using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Webhooks;

internal abstract record WebhookEvent(
    string ObjectType,
    string ObjectId,
    DateTimeOffset OccurredAt,
    string? CorrelationId = null,
    ChangeAttribution? Attribution = null,
    long Generation = 0);

internal sealed record ObjectCreatedEvent(
    string ObjectType,
    string ObjectId,
    DateTimeOffset OccurredAt,
    IReadOnlyDictionary<string, string?> Properties,
    string? CorrelationId = null,
    ChangeAttribution? Attribution = null,
    long Generation = 0)
    : WebhookEvent(ObjectType, ObjectId, OccurredAt, CorrelationId, Attribution, Generation);

internal sealed record ObjectPropertyChangedEvent(
    string ObjectType,
    string ObjectId,
    DateTimeOffset OccurredAt,
    string PropertyName,
    string? OldValue,
    string? NewValue,
    string? CorrelationId = null,
    ChangeAttribution? Attribution = null,
    long Generation = 0)
    : WebhookEvent(ObjectType, ObjectId, OccurredAt, CorrelationId, Attribution, Generation);

internal sealed record ObjectDeletedEvent(
    string ObjectType,
    string ObjectId,
    DateTimeOffset OccurredAt,
    string? CorrelationId = null,
    ChangeAttribution? Attribution = null,
    long Generation = 0)
    : WebhookEvent(ObjectType, ObjectId, OccurredAt, CorrelationId, Attribution, Generation);
