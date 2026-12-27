using System.Text.Json;
using DamianH.HubSpot.KiotaClient.V3.Webhooks.Webhooks.Models;
using DamianH.HubSpot.MockServer.Apis.Models;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Repositories.Webhook;

internal class WebhookRepository : ISnapshotParticipant
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Dictionary<string, SubscriptionResponse>> _subscriptions = new();
    private readonly Dictionary<string, SettingsResponse> _settings = new();
    private int _subscriptionCounter;

    public WebhookRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public string SnapshotKey => "webhooks";

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            return JsonSerializer.SerializeToElement(new
            {
                subscriptionCounter = _subscriptionCounter,
                settings = _settings.ToDictionary(kv => kv.Key, kv => new { targetUrl = kv.Value.TargetUrl, maxConcurrentRequests = kv.Value.Throttling?.MaxConcurrentRequests }),
                subscriptions = _subscriptions.ToDictionary(
                    kv => kv.Key,
                    kv => kv.Value.Values.Select(s => new
                    {
                        id = s.Id,
                        eventType = s.EventType?.ToString(),
                        objectTypeId = s.ObjectTypeId,
                        propertyName = s.PropertyName,
                        active = s.Active
                    }).ToList())
            });
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        lock (_lock)
        {
            Reset();
            var maxId = 0;

            if (state.TryGetProperty("settings", out var settingsEl) && settingsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var appProp in settingsEl.EnumerateObject())
                {
                    var targetUrl = appProp.Value.TryGetProperty("targetUrl", out var u) ? u.GetString() : null;
                    var maxConc = appProp.Value.TryGetProperty("maxConcurrentRequests", out var mc) &&
                                  mc.ValueKind == JsonValueKind.Number &&
                                  mc.TryGetInt32(out var m)
                        ? m
                        : 100;
                    if (!string.IsNullOrEmpty(targetUrl))
                    {
                        UpdateSettings(appProp.Name, new WebhookSettingsChangeRequest
                        {
                            TargetUrl = targetUrl,
                            Throttling = new WebhookThrottling { MaxConcurrentRequests = maxConc }
                        });
                    }
                }
            }

            if (state.TryGetProperty("subscriptions", out var subsEl) && subsEl.ValueKind == JsonValueKind.Object)
            {
                var now = _timeProvider.GetUtcNow();
                foreach (var appProp in subsEl.EnumerateObject())
                {
                    if (appProp.Value.ValueKind != JsonValueKind.Array) continue;
                    if (!_subscriptions.TryGetValue(appProp.Name, out var appSubscriptions))
                    {
                        appSubscriptions = new Dictionary<string, SubscriptionResponse>();
                        _subscriptions[appProp.Name] = appSubscriptions;
                    }
                    foreach (var subEl in appProp.Value.EnumerateArray())
                    {
                        var id = subEl.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        if (string.IsNullOrWhiteSpace(id))
                        {
                            id = (++_subscriptionCounter).ToString();
                        }
                        else if (int.TryParse(id, out var numericId) && numericId > maxId)
                        {
                            maxId = numericId;
                        }

                        EventType? eventType = null;
                        if (subEl.TryGetProperty("eventType", out var etEl) && etEl.ValueKind == JsonValueKind.String)
                        {
                            var etStr = etEl.GetString();
                            if (!string.IsNullOrWhiteSpace(etStr))
                            {
                                if (Enum.TryParse<EventType>(etStr, ignoreCase: true, out var parsedEt))
                                {
                                    eventType = parsedEt;
                                }
                                else
                                {
                                    eventType = MapEventType(etStr);
                                }
                            }
                        }

                        var subscription = new SubscriptionResponse
                        {
                            Id = id,
                            EventType = eventType,
                            ObjectTypeId = subEl.TryGetProperty("objectTypeId", out var otEl) ? otEl.GetString() : null,
                            PropertyName = subEl.TryGetProperty("propertyName", out var pnEl) ? pnEl.GetString() : null,
                            Active = !subEl.TryGetProperty("active", out var actEl) || actEl.ValueKind != JsonValueKind.False,
                            CreatedAt = now,
                            UpdatedAt = now
                        };

                        appSubscriptions[id] = subscription;
                    }
                }
            }

            if (state.TryGetProperty("subscriptionCounter", out var counterEl) && counterEl.TryGetInt32(out var counter))
            {
                _subscriptionCounter = Math.Max(counter, maxId);
            }
            else if (maxId > _subscriptionCounter)
            {
                _subscriptionCounter = maxId;
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _subscriptions.Clear();
            _settings.Clear();
            _subscriptionCounter = 0;
        }
    }

    public SubscriptionResponse CreateSubscription(string appId, WebhookSubscriptionCreateRequest request)
    {
        lock (_lock)
        {
            var subscriptionId = (++_subscriptionCounter).ToString();
            var now = _timeProvider.GetUtcNow();

            EventType? eventType = null;
            if (!string.IsNullOrEmpty(request.EventType))
            {
                eventType = MapEventType(request.EventType);
            }

            var subscription = new SubscriptionResponse
            {
                Id = subscriptionId,
                EventType = eventType,
                ObjectTypeId = request.ObjectTypeId,
                PropertyName = request.PropertyName,
                Active = request.Active ?? true,
                CreatedAt = now,
                UpdatedAt = now
            };

            if (!_subscriptions.TryGetValue(appId, out var appSubscriptions))
            {
                appSubscriptions = new Dictionary<string, SubscriptionResponse>();
                _subscriptions[appId] = appSubscriptions;
            }
            appSubscriptions[subscriptionId] = subscription;

            return subscription;
        }
    }

    private static EventType MapEventType(string eventTypeString) => eventTypeString switch
    {
        "contact.propertyChange" => EventType.ContactPropertyChange,
        "company.propertyChange" => EventType.CompanyPropertyChange,
        "deal.propertyChange" => EventType.DealPropertyChange,
        "ticket.propertyChange" => EventType.TicketPropertyChange,
        "product.propertyChange" => EventType.ProductPropertyChange,
        "line_item.propertyChange" => EventType.Line_itemPropertyChange,
        "contact.creation" => EventType.ContactCreation,
        "contact.deletion" => EventType.ContactDeletion,
        "contact.privacyDeletion" => EventType.ContactPrivacyDeletion,
        "company.creation" => EventType.CompanyCreation,
        "company.deletion" => EventType.CompanyDeletion,
        "deal.creation" => EventType.DealCreation,
        "deal.deletion" => EventType.DealDeletion,
        "ticket.creation" => EventType.TicketCreation,
        "ticket.deletion" => EventType.TicketDeletion,
        "product.creation" => EventType.ProductCreation,
        "product.deletion" => EventType.ProductDeletion,
        "line_item.creation" => EventType.Line_itemCreation,
        "line_item.deletion" => EventType.Line_itemDeletion,
        "conversation.creation" => EventType.ConversationCreation,
        "conversation.deletion" => EventType.ConversationDeletion,
        "conversation.newMessage" => EventType.ConversationNewMessage,
        "conversation.privacyDeletion" => EventType.ConversationPrivacyDeletion,
        "conversation.propertyChange" => EventType.ConversationPropertyChange,
        "contact.merge" => EventType.ContactMerge,
        "company.merge" => EventType.CompanyMerge,
        "deal.merge" => EventType.DealMerge,
        "ticket.merge" => EventType.TicketMerge,
        "product.merge" => EventType.ProductMerge,
        "line_item.merge" => EventType.Line_itemMerge,
        "contact.restore" => EventType.ContactRestore,
        "company.restore" => EventType.CompanyRestore,
        "deal.restore" => EventType.DealRestore,
        "ticket.restore" => EventType.TicketRestore,
        "product.restore" => EventType.ProductRestore,
        "line_item.restore" => EventType.Line_itemRestore,
        "contact.associationChange" => EventType.ContactAssociationChange,
        "company.associationChange" => EventType.CompanyAssociationChange,
        "deal.associationChange" => EventType.DealAssociationChange,
        "ticket.associationChange" => EventType.TicketAssociationChange,
        "line_item.associationChange" => EventType.Line_itemAssociationChange,
        "object.propertyChange" => EventType.ObjectPropertyChange,
        "object.creation" => EventType.ObjectCreation,
        "object.deletion" => EventType.ObjectDeletion,
        "object.merge" => EventType.ObjectMerge,
        "object.restore" => EventType.ObjectRestore,
        "object.associationChange" => EventType.ObjectAssociationChange,
        _ => throw new ArgumentException($"Unknown event type: {eventTypeString}")
    };

    public SubscriptionResponse? GetSubscription(string appId, string subscriptionId)
    {
        lock (_lock)
        {
            if (_subscriptions.TryGetValue(appId, out var appSubscriptions))
            {
                appSubscriptions.TryGetValue(subscriptionId, out var subscription);
                return subscription;
            }
            return null;
        }
    }

    public SubscriptionListResponse ListSubscriptions(string appId)
    {
        lock (_lock)
        {
            if (!_subscriptions.TryGetValue(appId, out var appSubscriptions))
            {
                appSubscriptions = new Dictionary<string, SubscriptionResponse>();
                _subscriptions[appId] = appSubscriptions;
            }

            return new SubscriptionListResponse
            {
                Results = appSubscriptions.Values.ToList()
            };
        }
    }

    public SubscriptionResponse? UpdateSubscription(string appId, string subscriptionId, WebhookSubscriptionPatchRequest request)
    {
        lock (_lock)
        {
            if (_subscriptions.TryGetValue(appId, out var appSubscriptions) &&
                appSubscriptions.TryGetValue(subscriptionId, out var subscription))
            {
                if (request.Active.HasValue)
                {
                    subscription.Active = request.Active.Value;
                }
                else if (request.Enabled.HasValue)
                {
                    subscription.Active = request.Enabled.Value;
                }
                subscription.UpdatedAt = _timeProvider.GetUtcNow();

                return subscription;
            }
            return null;
        }
    }

    public bool DeleteSubscription(string appId, string subscriptionId)
    {
        lock (_lock)
        {
            return _subscriptions.TryGetValue(appId, out var appSubscriptions) && appSubscriptions.Remove(subscriptionId);
        }
    }

    public BatchResponseSubscriptionResponse BatchUpdateSubscriptions(string appId, WebhookBatchInputRequest request)
    {
        lock (_lock)
        {
            var results = new List<SubscriptionResponse>();

            foreach (var updateRequest in request.Inputs ?? [])
            {
                if (updateRequest.Id == null)
                {
                    continue;
                }

                var updated = UpdateSubscription(appId, updateRequest.Id.Value.ToString(), new WebhookSubscriptionPatchRequest
                {
                    Active = updateRequest.Active
                });

                if (updated != null)
                {
                    results.Add(updated);
                }
            }

            var now = _timeProvider.GetUtcNow();
            return new BatchResponseSubscriptionResponse
            {
                Status = Status.COMPLETE,
                Results = results,
                StartedAt = now,
                CompletedAt = now
            };
        }
    }

    public SettingsResponse? GetSettings(string appId)
    {
        lock (_lock)
        {
            _settings.TryGetValue(appId, out var settings);
            return settings;
        }
    }

    public SettingsResponse UpdateSettings(string appId, WebhookSettingsChangeRequest request)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();

            var throttling = request.Throttling != null
                ? new ThrottlingSettings
                {
                    MaxConcurrentRequests = request.Throttling.MaxConcurrentRequests ?? 100
                }
                : null;

            var settings = new SettingsResponse
            {
                TargetUrl = request.TargetUrl,
                Throttling = throttling,
                CreatedAt = _settings.TryGetValue(appId, out var setting) ? setting.CreatedAt : now,
                UpdatedAt = now
            };

            _settings[appId] = settings;
            return settings;
        }
    }

    public bool ClearSettings(string appId)
    {
        lock (_lock)
        {
            return _settings.Remove(appId);
        }
    }

    public IEnumerable<string> GetAppIds()
    {
        lock (_lock)
        {
            return _subscriptions.Keys.ToList();
        }
    }
}
