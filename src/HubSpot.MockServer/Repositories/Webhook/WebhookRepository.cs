using System.Text.Json;
using DamianH.HubSpot.KiotaClient.Webhooks.Webhooks.V3.Models;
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

                        SubscriptionResponse_eventType? eventType = null;
                        if (subEl.TryGetProperty("eventType", out var etEl) && etEl.ValueKind == JsonValueKind.String)
                        {
                            var etStr = etEl.GetString();
                            if (!string.IsNullOrWhiteSpace(etStr))
                            {
                                if (Enum.TryParse<SubscriptionResponse_eventType>(etStr, ignoreCase: true, out var parsedEt))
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

            SubscriptionResponse_eventType? eventType = null;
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

    private static SubscriptionResponse_eventType MapEventType(string eventTypeString) => eventTypeString switch
    {
        "contact.propertyChange" => SubscriptionResponse_eventType.ContactPropertyChange,
        "company.propertyChange" => SubscriptionResponse_eventType.CompanyPropertyChange,
        "deal.propertyChange" => SubscriptionResponse_eventType.DealPropertyChange,
        "ticket.propertyChange" => SubscriptionResponse_eventType.TicketPropertyChange,
        "product.propertyChange" => SubscriptionResponse_eventType.ProductPropertyChange,
        "line_item.propertyChange" => SubscriptionResponse_eventType.Line_itemPropertyChange,
        "contact.creation" => SubscriptionResponse_eventType.ContactCreation,
        "contact.deletion" => SubscriptionResponse_eventType.ContactDeletion,
        "contact.privacyDeletion" => SubscriptionResponse_eventType.ContactPrivacyDeletion,
        "company.creation" => SubscriptionResponse_eventType.CompanyCreation,
        "company.deletion" => SubscriptionResponse_eventType.CompanyDeletion,
        "deal.creation" => SubscriptionResponse_eventType.DealCreation,
        "deal.deletion" => SubscriptionResponse_eventType.DealDeletion,
        "ticket.creation" => SubscriptionResponse_eventType.TicketCreation,
        "ticket.deletion" => SubscriptionResponse_eventType.TicketDeletion,
        "product.creation" => SubscriptionResponse_eventType.ProductCreation,
        "product.deletion" => SubscriptionResponse_eventType.ProductDeletion,
        "line_item.creation" => SubscriptionResponse_eventType.Line_itemCreation,
        "line_item.deletion" => SubscriptionResponse_eventType.Line_itemDeletion,
        "conversation.creation" => SubscriptionResponse_eventType.ConversationCreation,
        "conversation.deletion" => SubscriptionResponse_eventType.ConversationDeletion,
        "conversation.newMessage" => SubscriptionResponse_eventType.ConversationNewMessage,
        "conversation.privacyDeletion" => SubscriptionResponse_eventType.ConversationPrivacyDeletion,
        "conversation.propertyChange" => SubscriptionResponse_eventType.ConversationPropertyChange,
        "contact.merge" => SubscriptionResponse_eventType.ContactMerge,
        "company.merge" => SubscriptionResponse_eventType.CompanyMerge,
        "deal.merge" => SubscriptionResponse_eventType.DealMerge,
        "ticket.merge" => SubscriptionResponse_eventType.TicketMerge,
        "product.merge" => SubscriptionResponse_eventType.ProductMerge,
        "line_item.merge" => SubscriptionResponse_eventType.Line_itemMerge,
        "contact.restore" => SubscriptionResponse_eventType.ContactRestore,
        "company.restore" => SubscriptionResponse_eventType.CompanyRestore,
        "deal.restore" => SubscriptionResponse_eventType.DealRestore,
        "ticket.restore" => SubscriptionResponse_eventType.TicketRestore,
        "product.restore" => SubscriptionResponse_eventType.ProductRestore,
        "line_item.restore" => SubscriptionResponse_eventType.Line_itemRestore,
        "contact.associationChange" => SubscriptionResponse_eventType.ContactAssociationChange,
        "company.associationChange" => SubscriptionResponse_eventType.CompanyAssociationChange,
        "deal.associationChange" => SubscriptionResponse_eventType.DealAssociationChange,
        "ticket.associationChange" => SubscriptionResponse_eventType.TicketAssociationChange,
        "line_item.associationChange" => SubscriptionResponse_eventType.Line_itemAssociationChange,
        "object.propertyChange" => SubscriptionResponse_eventType.ObjectPropertyChange,
        "object.creation" => SubscriptionResponse_eventType.ObjectCreation,
        "object.deletion" => SubscriptionResponse_eventType.ObjectDeletion,
        "object.merge" => SubscriptionResponse_eventType.ObjectMerge,
        "object.restore" => SubscriptionResponse_eventType.ObjectRestore,
        "object.associationChange" => SubscriptionResponse_eventType.ObjectAssociationChange,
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
                Status = BatchResponseSubscriptionResponse_status.COMPLETE,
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
