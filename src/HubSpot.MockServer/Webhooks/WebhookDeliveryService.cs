using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DamianH.HubSpot.MockServer.Apis.Models;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Events;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Repositories.Webhook;
using Microsoft.Extensions.Hosting;

namespace DamianH.HubSpot.MockServer.Webhooks;

public sealed class WebhookDeliveryService : BackgroundService, IDomainEventSubscriber
{
    private readonly PortalConcurrencyGate _gate;
    private readonly WebhookEventChannel _channel;
    private readonly WebhookRepository _webhookRepository;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SimulatorOutbox _outbox;
    private readonly ObjectTypeRegistry _registry;
    private readonly TimeProvider _timeProvider;
    private readonly HubSpotSimulatorOptions _options;

    private static readonly Dictionary<string, string> ObjectTypeMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0-1"] = "contact",
        ["contacts"] = "contact",
        ["0-2"] = "company",
        ["companies"] = "company",
        ["0-3"] = "deal",
        ["deals"] = "deal",
        ["0-5"] = "ticket",
        ["tickets"] = "ticket",
        ["0-7"] = "product",
        ["products"] = "product",
        ["0-8"] = "line_item",
        ["line_items"] = "line_item",
        ["line-items"] = "line_item",
        ["0-14"] = "quote",
        ["quotes"] = "quote",
        ["0-48"] = "call",
        ["calls"] = "call",
        ["0-49"] = "email",
        ["emails"] = "email",
        ["0-47"] = "meeting",
        ["meetings"] = "meeting",
        ["0-46"] = "note",
        ["notes"] = "note",
        ["0-27"] = "task",
        ["tasks"] = "task",
        ["0-18"] = "communication",
        ["communications"] = "communication",
        ["0-116"] = "postal_mail",
        ["postal_mail"] = "postal_mail",
        ["0-19"] = "feedback_submission",
        ["feedback_submissions"] = "feedback_submission",
    };

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private long _eventIdCounter;

    internal WebhookDeliveryService(
        PortalConcurrencyGate gate,
        WebhookEventChannel channel,
        WebhookRepository webhookRepository,
        IHttpClientFactory httpClientFactory,
        SimulatorOutbox outbox,
        ObjectTypeRegistry registry,
        TimeProvider timeProvider,
        HubSpotSimulatorOptions options)
    {
        _gate = gate;
        _channel = channel;
        _webhookRepository = webhookRepository;
        _httpClientFactory = httpClientFactory;
        _outbox = outbox;
        _registry = registry;
        _timeProvider = timeProvider;
        _options = options;
    }

    public int Order => 900;

    public void OnEvent(DomainEvent domainEvent, EventDispatchContext context)
    {
        if (string.IsNullOrEmpty(domainEvent.ObjectTypeId) || string.IsNullOrEmpty(domainEvent.RecordId))
        {
            return;
        }

        var objectName = MapObjectType(domainEvent.ObjectTypeId);
        var generation = _gate.Generation;

        WebhookEvent? mapped = domainEvent.EventType switch
        {
            "record.created" => new ObjectCreatedEvent(
                objectName,
                domainEvent.RecordId,
                domainEvent.OccurredAt,
                domainEvent.Data ?? new Dictionary<string, string?>(),
                domainEvent.CorrelationId,
                domainEvent.Attribution,
                generation),
            "record.propertyChanged" when domainEvent.Data is not null &&
                                          domainEvent.Data.TryGetValue("propertyName", out var propName) &&
                                          !string.IsNullOrEmpty(propName) =>
                new ObjectPropertyChangedEvent(
                    objectName,
                    domainEvent.RecordId,
                    domainEvent.OccurredAt,
                    propName,
                    domainEvent.Data.GetValueOrDefault("oldValue"),
                    domainEvent.Data.GetValueOrDefault("newValue"),
                    domainEvent.CorrelationId,
                    domainEvent.Attribution,
                    generation),
            "record.deleted" => new ObjectDeletedEvent(
                objectName,
                domainEvent.RecordId,
                domainEvent.OccurredAt,
                domainEvent.CorrelationId,
                domainEvent.Attribution,
                generation),
            _ => null
        };

        if (mapped is not null)
        {
            _channel.Writer.TryWrite(mapped);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var webhookEvent in _channel.Reader.ReadAllAsync(stoppingToken))
        {
            await DeliverAsync(webhookEvent, stoppingToken);
        }
    }

    public async Task<WebhookDeliveryLogEntry?> ReplayAsync(string deliveryId, CancellationToken cancellationToken = default)
    {
        WebhookDeliveryLogEntry? original;
        long generation;
        CancellationToken generationToken;
        using (await _gate.EnterReadAsync(cancellationToken))
        {
            (generation, generationToken) = _gate.CaptureGeneration();
            original = _outbox.GetWebhookDelivery(deliveryId);
        }

        if (original is null)
        {
            return null;
        }

        var nextAttempt = original.AttemptNumber + 1;
        var bodyJson = UpdatePayloadAttemptNumber(original.RequestBody, nextAttempt);

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, generationToken);
        return await SendSignedPayloadAsync(
            original.AppId,
            original.TargetUrl,
            bodyJson,
            nextAttempt,
            original.CorrelationId,
            generation,
            linkedCts.Token,
            cancellationToken);
    }

    private static string UpdatePayloadAttemptNumber(string requestBody, int attemptNumber)
    {
        try
        {
            if (JsonNode.Parse(requestBody) is JsonArray array)
            {
                var updated = false;
                foreach (var item in array)
                {
                    if (item is JsonObject obj && obj.ContainsKey("attemptNumber"))
                    {
                        obj["attemptNumber"] = attemptNumber;
                        updated = true;
                    }
                }

                if (updated)
                {
                    return array.ToJsonString();
                }
            }
        }
        catch (JsonException)
        {
        }

        return requestBody;
    }

    private static string MapChangeSource(ChangeAttribution? attribution) =>
        string.IsNullOrWhiteSpace(attribution?.SourceType)
            ? "API"
            : attribution.SourceType.Trim().ToUpperInvariant() switch
            {
                "WORKFLOW" => "WORKFLOWS",
                var sourceType => sourceType
            };

    private async Task DeliverAsync(WebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        if (webhookEvent.Generation != _gate.Generation)
        {
            return;
        }

        var occurredAtMs = webhookEvent.OccurredAt.ToUnixTimeMilliseconds();
        var changeSource = MapChangeSource(webhookEvent.Attribution);
        var pendingDeliveries = new List<(string AppId, string TargetUrl, List<WebhookEventPayload> Payloads)>();
        CancellationToken generationToken;

        using (await _gate.EnterReadAsync(cancellationToken))
        {
            var (currentGeneration, capturedToken) = _gate.CaptureGeneration();
            if (webhookEvent.Generation != currentGeneration)
            {
                return;
            }

            generationToken = capturedToken;
            var hubSpotObjectType = MapObjectType(webhookEvent.ObjectType);

            foreach (var appId in _webhookRepository.GetAppIds())
            {
                var settings = _webhookRepository.GetSettings(appId);
                if (settings?.TargetUrl is not { Length: > 0 } targetUrl)
                {
                    continue;
                }

                var subscriptions = _webhookRepository.ListSubscriptions(appId).Results ?? [];
                var payloads = new List<WebhookEventPayload>();

                foreach (var subscription in subscriptions)
                {
                    if (subscription.Active != true) continue;

                    var eventTypeName = subscription.EventType?.ToString();
                    if (eventTypeName is null) continue;

                    var expectedEventTypeName = webhookEvent switch
                    {
                        ObjectCreatedEvent => $"{hubSpotObjectType}Creation",
                        ObjectPropertyChangedEvent => $"{hubSpotObjectType}PropertyChange",
                        ObjectDeletedEvent => $"{hubSpotObjectType}Deletion",
                        _ => null
                    };

                    if (expectedEventTypeName is null) continue;

                    if (!string.Equals(eventTypeName, expectedEventTypeName, StringComparison.OrdinalIgnoreCase))
                    {
                        var genericExpected = webhookEvent switch
                        {
                            ObjectCreatedEvent => "ObjectCreation",
                            ObjectPropertyChangedEvent => "ObjectPropertyChange",
                            ObjectDeletedEvent => "ObjectDeletion",
                            _ => null
                        };
                        if (genericExpected is null ||
                            !string.Equals(eventTypeName, genericExpected, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }

                    if (webhookEvent is ObjectPropertyChangedEvent propEvent)
                    {
                        if (!string.IsNullOrEmpty(subscription.PropertyName) &&
                            !string.Equals(subscription.PropertyName, propEvent.PropertyName, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        payloads.Add(new WebhookEventPayload
                        {
                            EventId = Interlocked.Increment(ref _eventIdCounter),
                            SubscriptionId = subscription.Id,
                            AppId = int.TryParse(appId, out var aid) ? aid : 0,
                            OccurredAt = occurredAtMs,
                            SubscriptionType = $"{hubSpotObjectType}.propertyChange",
                            AttemptNumber = 0,
                            ObjectId = webhookEvent.ObjectId,
                            PropertyName = propEvent.PropertyName,
                            PropertyValue = propEvent.NewValue,
                            ChangeSource = changeSource
                        });
                    }
                    else
                    {
                        var subscriptionTypeSuffix = webhookEvent switch
                        {
                            ObjectCreatedEvent => "creation",
                            ObjectDeletedEvent => "deletion",
                            _ => "unknown"
                        };

                        payloads.Add(new WebhookEventPayload
                        {
                            EventId = Interlocked.Increment(ref _eventIdCounter),
                            SubscriptionId = subscription.Id,
                            AppId = int.TryParse(appId, out var aid) ? aid : 0,
                            OccurredAt = occurredAtMs,
                            SubscriptionType = $"{hubSpotObjectType}.{subscriptionTypeSuffix}",
                            AttemptNumber = 0,
                            ObjectId = webhookEvent.ObjectId,
                            ChangeSource = changeSource
                        });
                    }
                }

                if (payloads.Count > 0)
                {
                    pendingDeliveries.Add((appId, targetUrl, payloads));
                }
            }
        }

        if (pendingDeliveries.Count == 0)
        {
            return;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, generationToken);

        foreach (var (appId, targetUrl, payloads) in pendingDeliveries)
        {
            if (linkedCts.IsCancellationRequested || _gate.Generation != webhookEvent.Generation)
            {
                return;
            }

            var maxAttempts = Math.Max(1, _options.WebhookMaxRetryAttempts);
            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                if (linkedCts.IsCancellationRequested || _gate.Generation != webhookEvent.Generation)
                {
                    return;
                }

                var attemptPayloads = attempt == 0
                    ? payloads
                    : payloads.Select(p => p with { AttemptNumber = attempt }).ToList();
                var bodyJson = JsonSerializer.Serialize(attemptPayloads, SerializerOptions);
                var result = await SendSignedPayloadAsync(
                    appId,
                    targetUrl,
                    bodyJson,
                    attempt,
                    webhookEvent.CorrelationId,
                    webhookEvent.Generation,
                    linkedCts.Token,
                    cancellationToken);
                if (result is null)
                {
                    return;
                }

                if (result.Succeeded)
                {
                    break;
                }

                if (attempt + 1 < maxAttempts && _options.WebhookRetryBaseDelay > TimeSpan.Zero)
                {
                    try
                    {
                        await Task.Delay(_options.WebhookRetryBaseDelay * (attempt + 1), _timeProvider, linkedCts.Token);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                }
            }
        }
    }

    private async Task<WebhookDeliveryLogEntry?> SendSignedPayloadAsync(
        string appId,
        string targetUrl,
        string bodyJson,
        int attemptNumber,
        string? correlationId,
        long expectedGeneration,
        CancellationToken deliveryToken,
        CancellationToken callerCancellationToken)
    {
        callerCancellationToken.ThrowIfCancellationRequested();
        if (_gate.Generation != expectedGeneration)
        {
            return null;
        }

        // Use wall-clock UTC for transport signature timestamps so real v3 validators accept requests even when SimulatorClock is frozen.
        var timestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var signature = WebhookSignatureV3.Compute(_options.WebhookClientSecret, "POST", targetUrl, bodyJson, timestampMs);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["X-HubSpot-Request-Timestamp"] = timestampMs,
            ["X-HubSpot-Signature-v3"] = signature,
            ["X-HubSpot-Signature-Version"] = "v3"
        };

        int? statusCode = null;
        string? responseBody = null;
        string? error = null;
        var succeeded = false;

        try
        {
            var client = _httpClientFactory.CreateClient(nameof(WebhookDeliveryService));
            using var request = new HttpRequestMessage(HttpMethod.Post, targetUrl)
            {
                Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
            };
            foreach (var (k, v) in headers)
            {
                request.Headers.TryAddWithoutValidation(k, v);
            }

            using var response = await client.SendAsync(request, deliveryToken);
            statusCode = (int)response.StatusCode;
            responseBody = await response.Content.ReadAsStringAsync(deliveryToken);
            succeeded = response.IsSuccessStatusCode;
        }
        catch (HttpRequestException ex)
        {
            error = ex.Message;
        }
        catch (OperationCanceledException ex) when (!callerCancellationToken.IsCancellationRequested)
        {
            if (_gate.Generation != expectedGeneration)
            {
                return null;
            }

            error = ex.Message;
        }

        using (await _gate.EnterReadAsync(CancellationToken.None))
        {
            if (_gate.Generation != expectedGeneration)
            {
                return null;
            }

            var entry = new WebhookDeliveryLogEntry(
                Guid.NewGuid().ToString("N"),
                appId,
                targetUrl,
                bodyJson,
                headers,
                statusCode,
                responseBody,
                attemptNumber,
                succeeded,
                error,
                _timeProvider.GetUtcNow(),
                correlationId);

            _outbox.RecordWebhookDelivery(entry);
            return entry;
        }
    }

    private string MapObjectType(string routeOrCanonical)
    {
        if (ObjectTypeMap.TryGetValue(routeOrCanonical, out var mapped))
        {
            return mapped;
        }

        var def = _registry.GetObjectType(routeOrCanonical);
        if (def is not null && ObjectTypeMap.TryGetValue(def.ObjectTypeId, out var fromCanonical))
        {
            return fromCanonical;
        }

        return def?.Name ?? routeOrCanonical;
    }
}
