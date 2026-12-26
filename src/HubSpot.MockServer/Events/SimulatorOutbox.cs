using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Events;

public sealed record OutboxEmailEntry(
    string Id,
    string Kind,
    string? EmailId,
    string? To,
    string? From,
    string? Subject,
    string? StatusId,
    JsonElement? Payload,
    DateTimeOffset SentAt,
    string? CorrelationId);

public sealed record OutboxTimelineEntry(
    string Id,
    string EventTemplateId,
    string? ObjectId,
    string? Email,
    Dictionary<string, string>? Tokens,
    DateTimeOffset OccurredAt,
    string? CorrelationId);

public sealed record WebhookDeliveryLogEntry(
    string DeliveryId,
    string AppId,
    string TargetUrl,
    string RequestBody,
    Dictionary<string, string> RequestHeaders,
    int? StatusCode,
    string? ResponseBody,
    int AttemptNumber,
    bool Succeeded,
    string? Error,
    DateTimeOffset Timestamp,
    string? CorrelationId);

public sealed class SimulatorOutbox(TimeProvider timeProvider) : ISnapshotParticipant
{
    private const int MaxEntries = 500;
    private readonly Lock _lock = new();
    private readonly LinkedList<OutboxEmailEntry> _emails = new();
    private readonly LinkedList<OutboxTimelineEntry> _timelineEvents = new();
    private readonly LinkedList<WebhookDeliveryLogEntry> _webhookDeliveries = new();

    public string SnapshotKey => "outbox";

    public OutboxEmailEntry RecordEmail(
        string kind,
        string? emailId,
        string? to,
        string? from,
        string? subject,
        string? statusId,
        JsonElement? payload,
        string? correlationId = null)
    {
        var entry = new OutboxEmailEntry(
            Guid.NewGuid().ToString("N"),
            kind,
            emailId,
            to,
            from,
            subject,
            statusId,
            payload?.Clone(),
            timeProvider.GetUtcNow(),
            correlationId);

        lock (_lock)
        {
            _emails.AddFirst(entry);
            while (_emails.Count > MaxEntries) _emails.RemoveLast();
        }

        return entry;
    }

    public OutboxTimelineEntry RecordTimelineEvent(
        string eventTemplateId,
        string? objectId,
        string? email,
        Dictionary<string, string>? tokens,
        string? correlationId = null,
        DateTimeOffset? occurredAt = null)
    {
        var entry = new OutboxTimelineEntry(
            Guid.NewGuid().ToString("N"),
            eventTemplateId,
            objectId,
            email,
            tokens is null ? null : new Dictionary<string, string>(tokens, StringComparer.OrdinalIgnoreCase),
            occurredAt ?? timeProvider.GetUtcNow(),
            correlationId);

        lock (_lock)
        {
            _timelineEvents.AddFirst(entry);
            while (_timelineEvents.Count > MaxEntries) _timelineEvents.RemoveLast();
        }

        return entry;
    }

    public void RecordWebhookDelivery(WebhookDeliveryLogEntry entry)
    {
        lock (_lock)
        {
            _webhookDeliveries.AddFirst(entry);
            while (_webhookDeliveries.Count > MaxEntries) _webhookDeliveries.RemoveLast();
        }
    }

    public IReadOnlyList<OutboxEmailEntry> GetEmails(int limit = 100)
    {
        lock (_lock) return _emails.Take(Math.Clamp(limit, 1, MaxEntries)).ToList();
    }

    public IReadOnlyList<OutboxTimelineEntry> GetTimelineEvents(int limit = 100)
    {
        lock (_lock) return _timelineEvents.Take(Math.Clamp(limit, 1, MaxEntries)).ToList();
    }

    public IReadOnlyList<WebhookDeliveryLogEntry> GetWebhookDeliveries(int limit = 100)
    {
        lock (_lock) return _webhookDeliveries.Take(Math.Clamp(limit, 1, MaxEntries)).ToList();
    }

    public WebhookDeliveryLogEntry? GetWebhookDelivery(string deliveryId)
    {
        lock (_lock)
        {
            return _webhookDeliveries.FirstOrDefault(d => string.Equals(d.DeliveryId, deliveryId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            return JsonSerializer.SerializeToElement(new OutboxSnapshotData
            {
                Emails = _emails.ToList(),
                TimelineEvents = _timelineEvents.ToList(),
                WebhookDeliveries = _webhookDeliveries.ToList()
            });
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        var data = JsonSerializer.Deserialize<OutboxSnapshotData>(state.GetRawText());
        if (data is null) return;

        lock (_lock)
        {
            _emails.Clear();
            foreach (var e in data.Emails.Take(MaxEntries)) _emails.AddLast(e);

            _timelineEvents.Clear();
            foreach (var t in data.TimelineEvents.Take(MaxEntries)) _timelineEvents.AddLast(t);

            _webhookDeliveries.Clear();
            foreach (var w in data.WebhookDeliveries.Take(MaxEntries)) _webhookDeliveries.AddLast(w);
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _emails.Clear();
            _timelineEvents.Clear();
            _webhookDeliveries.Clear();
        }
    }

    private sealed class OutboxSnapshotData
    {
        public List<OutboxEmailEntry> Emails { get; set; } = [];
        public List<OutboxTimelineEntry> TimelineEvents { get; set; } = [];
        public List<WebhookDeliveryLogEntry> WebhookDeliveries { get; set; } = [];
    }
}
