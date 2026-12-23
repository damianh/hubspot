using System.Collections.Concurrent;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Repositories.Timeline;

internal class TimelineRepository : ISnapshotParticipant
{
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, TimelineEventTemplate> _templates = new();
    private readonly ConcurrentDictionary<string, TimelineEvent> _events = new();
    private readonly ConcurrentDictionary<string, List<string>> _objectEvents = new();

    public TimelineRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public string SnapshotKey => "timeline";

    public JsonElement ExportSnapshot() =>
        JsonSerializer.SerializeToElement(new
        {
            templates = _templates.Values.ToList(),
            events = _events.Values.ToList()
        });

    public void ImportSnapshot(JsonElement state)
    {
        Reset();
        if (state.TryGetProperty("templates", out var tEl) && tEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in tEl.Deserialize<List<TimelineEventTemplate>>() ?? [])
            {
                if (!string.IsNullOrEmpty(t.Id)) _templates[t.Id] = t;
            }
        }
        if (state.TryGetProperty("events", out var eEl) && eEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in eEl.Deserialize<List<TimelineEvent>>() ?? [])
            {
                if (!string.IsNullOrEmpty(e.Id))
                {
                    _events[e.Id] = e;
                    var key = $"{e.ObjectType}:{e.ObjectId}";
                    _objectEvents.GetOrAdd(key, _ => []).Add(e.Id);
                }
            }
        }
    }

    public void Reset()
    {
        _templates.Clear();
        _events.Clear();
        _objectEvents.Clear();
    }

    public TimelineEventTemplate CreateEventTemplate(
        string name,
        string objectType,
        List<EventToken> tokens,
        string headerTemplate,
        string? detailTemplate = null)
    {
        var templateId = GenerateTemplateId();
        var template = new TimelineEventTemplate
        {
            Id = templateId,
            Name = name,
            ObjectType = objectType,
            Tokens = tokens,
            HeaderTemplate = headerTemplate,
            DetailTemplate = detailTemplate ?? "<div>{{tokens}}</div>",
            CreatedAt = _timeProvider.GetUtcNow(),
            UpdatedAt = _timeProvider.GetUtcNow()
        };

        _templates[templateId] = template;

        return template;
    }

    public TimelineEventTemplate? GetEventTemplate(string templateId) => _templates.GetValueOrDefault(templateId);

    public List<TimelineEventTemplate> ListEventTemplates() => _templates.Values.OrderBy(t => t.Name).ToList();

    public TimelineEventTemplate? UpdateEventTemplate(string templateId,
        string? name = null,
        List<EventToken>? tokens = null,
        string? headerTemplate = null,
        string? detailTemplate = null)
    {
        if (!_templates.TryGetValue(templateId, out var template))
        {
            return null;
        }

        if (name != null)
        {
            template.Name = name;
        }

        if (tokens != null)
        {
            template.Tokens = tokens;
        }

        if (headerTemplate != null)
        {
            template.HeaderTemplate = headerTemplate;
        }

        if (detailTemplate != null)
        {
            template.DetailTemplate = detailTemplate;
        }

        template.UpdatedAt = _timeProvider.GetUtcNow();

        return template;
    }

    public bool DeleteEventTemplate(string templateId) => _templates.TryRemove(templateId, out _);

    public TimelineEvent CreateEvent(
        string eventTemplateId,
        string objectType,
        string objectId,
        Dictionary<string, string> tokens,
        DateTimeOffset? timestamp = null)
    {
        var eventId = GenerateEventId();
        var timelineEvent = new TimelineEvent
        {
            Id = eventId,
            EventTemplateId = eventTemplateId,
            ObjectType = objectType,
            ObjectId = objectId,
            Tokens = tokens,
            Timestamp = timestamp ?? _timeProvider.GetUtcNow(),
            CreatedAt = _timeProvider.GetUtcNow()
        };

        _events[eventId] = timelineEvent;

        // Track event by object
        var key = $"{objectType}:{objectId}";
        if (!_objectEvents.TryGetValue(key, out var eventList))
        {
            eventList = [];
            _objectEvents[key] = eventList;
        }

        eventList.Add(eventId);

        return timelineEvent;
    }

    public TimelineEvent? GetEvent(string eventId) => _events.GetValueOrDefault(eventId);

    public List<TimelineEvent> ListEvents(string objectType, string objectId)
    {
        var key = $"{objectType}:{objectId}";
        if (!_objectEvents.TryGetValue(key, out var eventIds))
        {
            return [];
        }

        return eventIds
            .Select(id => _events.GetValueOrDefault(id))
            .Where(e => e != null)
            .Cast<TimelineEvent>()
            .OrderByDescending(e => e.Timestamp)
            .ToList();
    }

    public bool DeleteEvent(string eventId)
    {
        if (!_events.TryRemove(eventId, out var evt))
        {
            return false;
        }

        // Remove from object events
        var key = $"{evt.ObjectType}:{evt.ObjectId}";
        if (_objectEvents.TryGetValue(key, out var eventIds))
        {
            eventIds.Remove(eventId);
        }

        return true;
    }

    private static int _templateIdCounter;
    private static string GenerateTemplateId() => $"template-{Interlocked.Increment(ref _templateIdCounter)}";

    private static int _eventIdCounter;
    private static string GenerateEventId() => $"event-{Interlocked.Increment(ref _eventIdCounter)}";
}
