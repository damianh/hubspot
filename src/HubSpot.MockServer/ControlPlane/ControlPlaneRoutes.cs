using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Engines;
using DamianH.HubSpot.MockServer.Events;
using DamianH.HubSpot.MockServer.Extensions;
using DamianH.HubSpot.MockServer.Policies;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Repositories.List;
using DamianH.HubSpot.MockServer.Repositories.Owner;
using DamianH.HubSpot.MockServer.Repositories.Webhook;
using DamianH.HubSpot.MockServer.Seeds;
using DamianH.HubSpot.MockServer.Storage;
using DamianH.HubSpot.MockServer.Webhooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DamianH.HubSpot.MockServer.ControlPlane;

internal static class ControlPlaneRoutes
{
    public static void MapControlPlane(WebApplication app)
    {
        var sim = app.MapGroup("/_sim").WithTags("Simulator Control Plane");

        // --- Health ---
        sim.MapGet("/health", (
            HubSpotSimulatorOptions options,
            SimulatorClock clock,
            ObjectTypeRegistry registry,
            CrmRecordStore records,
            AssociationGraph associations,
            TokenBucketRateLimiter rateLimiter,
            FaultInjectionStore faultStore) =>
        {
            var objectTypes = registry.ListObjectTypes();
            var counts = objectTypes.ToDictionary(
                ot => ot.ObjectTypeId,
                ot => records.GetAll(ot.ObjectTypeId).Count);

            return Results.Ok(new
            {
                status = "ok",
                portalId = options.PortalId,
                strictValidation = options.StrictValidation,
                clock = new { now = clock.GetUtcNow(), isFrozen = clock.IsFrozen },
                recordCounts = counts,
                totalRecords = counts.Values.Sum(),
                rateLimit = rateLimiter.GetConfig(),
                activeFaultRules = faultStore.GetRules().Count(r => r.Enabled)
            });
        });

        // --- Snapshots & Reset ---
        sim.MapGet("/snapshot", (PortalState portal) =>
            Results.Content(portal.ExportJson(), "application/json"));

        sim.MapPost("/snapshot", async (HttpRequest request, PortalState portal) =>
        {
            using var reader = new StreamReader(request.Body);
            var json = await reader.ReadToEndAsync();
            if (string.IsNullOrWhiteSpace(json))
            {
                return Results.BadRequest(new { status = "error", message = "Snapshot JSON body is required." });
            }

            try
            {
                portal.ImportJson(json);
                return Results.Ok(new { status = "restored" });
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException)
            {
                return Results.BadRequest(new { status = "error", message = $"Invalid snapshot payload: {ex.Message}" });
            }
        });

        sim.MapPost("/reset", ([FromQuery] string? seed, PortalState portal, SeedCatalog seeds) =>
        {
            if (!string.IsNullOrWhiteSpace(seed))
            {
                if (!seeds.ApplySeed(seed))
                {
                    return Results.NotFound(new { status = "error", message = $"Unknown seed pack '{seed}'." });
                }
                return Results.Ok(new { status = "reset", seed });
            }

            portal.Reset();
            return Results.Ok(new { status = "reset" });
        });

        // --- Seeds ---
        sim.MapGet("/seeds", (SeedCatalog seeds) => Results.Ok(new { seeds = seeds.ListSeeds() }));

        sim.MapPost("/seed/{name}", (string name, SeedCatalog seeds) =>
            seeds.ApplySeed(name)
                ? Results.Ok(new { status = "seeded", seed = name })
                : Results.NotFound(new { status = "error", message = $"Unknown seed pack '{name}'." }));

        // --- Clock ---
        sim.MapGet("/clock", (SimulatorClock clock) =>
            Results.Ok(new { now = clock.GetUtcNow(), isFrozen = clock.IsFrozen }));

        sim.MapPost("/clock/freeze", ([FromBody] ClockSetRequest? req, SimulatorClock clock) =>
        {
            clock.Freeze(req?.Timestamp);
            return Results.Ok(new { now = clock.GetUtcNow(), isFrozen = clock.IsFrozen });
        });

        sim.MapPost("/clock/advance", ([FromBody] ClockAdvanceRequest req, SimulatorClock clock) =>
        {
            var delta = TimeSpan.FromSeconds(req.Seconds)
                + TimeSpan.FromMinutes(req.Minutes)
                + TimeSpan.FromHours(req.Hours)
                + TimeSpan.FromDays(req.Days);
            clock.Advance(delta);
            return Results.Ok(new { now = clock.GetUtcNow(), isFrozen = clock.IsFrozen });
        });

        sim.MapPost("/clock/set", ([FromBody] ClockSetRequest req, SimulatorClock clock) =>
        {
            if (!req.Timestamp.HasValue)
            {
                return Results.BadRequest(new { status = "error", message = "timestamp is required." });
            }
            clock.SetUtcNow(req.Timestamp.Value);
            return Results.Ok(new { now = clock.GetUtcNow(), isFrozen = clock.IsFrozen });
        });

        sim.MapPost("/clock/resume", (SimulatorClock clock) =>
        {
            clock.Unfreeze();
            return Results.Ok(new { now = clock.GetUtcNow(), isFrozen = clock.IsFrozen });
        });

        // --- Events & SSE live stream ---
        sim.MapGet("/events", (
            [FromQuery] int? limit,
            [FromQuery] string? correlationId,
            [FromQuery] string? eventType,
            DomainEventBus eventBus) =>
        {
            var events = eventBus.GetRecentEvents(limit ?? 100).AsEnumerable();
            if (!string.IsNullOrWhiteSpace(correlationId))
            {
                events = events.Where(e => string.Equals(e.CorrelationId, correlationId, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(eventType))
            {
                events = events.Where(e => e.EventType.Contains(eventType, StringComparison.OrdinalIgnoreCase));
            }
            return Results.Ok(new { results = events.ToList() });
        });

        sim.MapGet("/events/stream", async (HttpContext context, DomainEventBus eventBus, CancellationToken ct) =>
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.Headers.ContentType = "text/event-stream";
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.Headers["X-Accel-Buffering"] = "no";

            var (subId, reader) = eventBus.SubscribeLive();
            try
            {
                await context.Response.StartAsync(ct);
                await context.Response.WriteAsync("event: connected\ndata: {\"status\":\"connected\"}\n\n", ct);
                await context.Response.Body.FlushAsync(ct);

                await foreach (var evt in reader.ReadAllAsync(ct))
                {
                    var payload = JsonSerializer.Serialize(evt, JsonOptions);
                    await context.Response.WriteAsync($"event: domain_event\ndata: {payload}\n\n", ct);
                    await context.Response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected
            }
            finally
            {
                eventBus.UnsubscribeLive(subId);
            }
        });

        // --- Webhooks Inspector & Replay ---
        sim.MapGet("/webhooks/deliveries", ([FromQuery] int? limit, SimulatorOutbox outbox) =>
            Results.Ok(new { results = outbox.GetWebhookDeliveries(limit ?? 100) }));

        sim.MapPost("/webhooks/deliveries/{deliveryId}/replay", async (string deliveryId, WebhookDeliveryService deliverySvc, CancellationToken ct) =>
        {
            var entry = await deliverySvc.ReplayAsync(deliveryId, ct);
            return entry is null ? Results.NotFound() : Results.Ok(entry);
        });

        sim.MapGet("/webhooks/apps", (WebhookRepository webhookRepo) =>
        {
            var apps = webhookRepo.GetAppIds().Select(appId => new
            {
                appId,
                settings = webhookRepo.GetSettings(appId),
                subscriptions = webhookRepo.ListSubscriptions(appId).Results
            }).ToList();
            return Results.Ok(new { results = apps });
        });

        // --- Outbox ---
        sim.MapGet("/outbox/emails", ([FromQuery] int? limit, SimulatorOutbox outbox) =>
            Results.Ok(new { results = outbox.GetEmails(limit ?? 100) }));

        sim.MapGet("/outbox/timeline", ([FromQuery] int? limit, SimulatorOutbox outbox) =>
            Results.Ok(new { results = outbox.GetTimelineEvents(limit ?? 100) }));

        // --- Workflows ---
        sim.MapGet("/workflows", (WorkflowEngine workflows) =>
            Results.Ok(new { results = workflows.GetAllWorkflows() }));

        sim.MapPost("/workflows", ([FromBody] WorkflowDefinition wf, WorkflowEngine workflows) =>
        {
            try
            {
                var created = workflows.CreateWorkflow(wf);
                return Results.Created($"/_sim/workflows/{created.Id}", created);
            }
            catch (FilterValidationException ex)
            {
                return Results.BadRequest(new { status = "error", message = ex.Message, category = "VALIDATION_ERROR" });
            }
        });

        sim.MapPut("/workflows/{id}", (string id, [FromBody] WorkflowDefinition update, WorkflowEngine workflows) =>
        {
            try
            {
                var updated = workflows.UpdateWorkflow(id, wf =>
                {
                    wf.Name = update.Name;
                    wf.ObjectTypeId = update.ObjectTypeId;
                    wf.Enabled = update.Enabled;
                    wf.AllowReEnrollment = update.AllowReEnrollment;
                    wf.Trigger = update.Trigger;
                    wf.Actions = update.Actions;
                });
                return updated is null ? Results.NotFound() : Results.Ok(updated);
            }
            catch (FilterValidationException ex)
            {
                return Results.BadRequest(new { status = "error", message = ex.Message, category = "VALIDATION_ERROR" });
            }
        });

        sim.MapDelete("/workflows/{id}", (string id, WorkflowEngine workflows) =>
            workflows.DeleteWorkflow(id) ? Results.NoContent() : Results.NotFound());

        sim.MapPost("/workflows/{id}/enroll/{recordId}", (string id, string recordId, WorkflowEngine workflows) =>
        {
            var exec = workflows.EnrollManually(id, recordId);
            return exec is null ? Results.NotFound() : Results.Ok(exec);
        });

        sim.MapGet("/workflows/executions", ([FromQuery] string? workflowId, [FromQuery] int? limit, WorkflowEngine workflows) =>
            Results.Ok(new { results = workflows.GetExecutions(workflowId, limit ?? 100) }));

        // --- Policies: Rate Limiting ---
        sim.MapGet("/policies/ratelimit", (TokenBucketRateLimiter limiter) =>
            Results.Ok(limiter.GetConfig()));

        sim.MapPut("/policies/ratelimit", ([FromBody] RateLimitUpdateRequest req, TokenBucketRateLimiter limiter) =>
            Results.Ok(limiter.Configure(req.Enabled, req.BurstLimit, req.BurstWindowMs, req.DailyLimit)));

        sim.MapPost("/policies/ratelimit/reset", (TokenBucketRateLimiter limiter) =>
        {
            limiter.ResetBuckets();
            return Results.Ok(limiter.GetConfig());
        });

        // --- Policies: Fault Injection ---
        sim.MapGet("/policies/faults", (FaultInjectionStore store) =>
            Results.Ok(new { results = store.GetRules() }));

        sim.MapPost("/policies/faults", ([FromBody] FaultRule rule, FaultInjectionStore store) =>
        {
            var added = store.AddRule(rule);
            return Results.Created($"/_sim/policies/faults/{added.Id}", added);
        });

        sim.MapDelete("/policies/faults/{id}", (string id, FaultInjectionStore store) =>
            store.RemoveRule(id) ? Results.NoContent() : Results.NotFound());

        sim.MapDelete("/policies/faults", (FaultInjectionStore store) =>
        {
            store.Clear();
            return Results.NoContent();
        });

        // --- Aggregated UI Metadata (single fast bootstrap for Blazor WASM SPA) ---
        sim.MapGet("/ui/metadata", (
            HubSpotSimulatorOptions options,
            SimulatorClock clock,
            ObjectTypeRegistry registry,
            CrmRecordStore records,
            OwnerRepository owners,
            ListRepository lists,
            WorkflowEngine workflows,
            TokenBucketRateLimiter rateLimiter,
            FaultInjectionStore faultStore,
            SeedCatalog seeds,
            UiExtensionRegistry extensions) =>
        {
            var objectTypes = registry.ListObjectTypes()
                .Select(ot => new
                {
                    objectTypeId = ot.ObjectTypeId,
                    name = ot.Name,
                    singularLabel = ot.SingularLabel,
                    pluralLabel = ot.PluralLabel,
                    routeSegment = ot.RouteSegment ?? ot.Name,
                    isCustom = ot.IsCustom,
                    primaryDisplayProperty = ot.PrimaryDisplayProperty,
                    secondaryDisplayProperties = ot.SecondaryDisplayProperties,
                    requiredProperties = ot.RequiredProperties,
                    searchableProperties = ot.SearchableProperties,
                    supportsPipelines = ot.SupportsPipelines,
                    pipelinePropertyName = ot.PipelinePropertyName,
                    stagePropertyName = ot.StagePropertyName,
                    recordCount = records.GetAll(ot.ObjectTypeId).Count,
                    properties = registry.GetProperties(ot.ObjectTypeId),
                    pipelines = registry.GetPipelines(ot.ObjectTypeId)
                })
                .ToList();

            var (allOwners, _) = owners.GetAllOwners(limit: 200);

            return Results.Ok(new
            {
                portalId = options.PortalId,
                strictValidation = options.StrictValidation,
                clock = new { now = clock.GetUtcNow(), isFrozen = clock.IsFrozen },
                objectTypes,
                owners = allOwners,
                lists = lists.GetAllLists().Select(l => new
                {
                    listId = l.Id,
                    name = l.Name,
                    objectTypeId = l.ObjectTypeId,
                    processingType = l.ProcessingType,
                    memberCount = l.Id is null ? 0 : lists.GetMemberships(l.Id).Count(),
                    updatedAt = l.UpdatedAt
                }),
                workflows = workflows.GetAllWorkflows(),
                rateLimit = rateLimiter.GetConfig(),
                faults = faultStore.GetRules(),
                seeds = seeds.ListSeeds(),
                extensions = extensions.ListExtensions().Select(e => new
                {
                    appId = e.AppId,
                    uid = e.Uid,
                    name = e.Name,
                    description = e.Description,
                    location = e.Location,
                    objectTypes = e.ObjectTypes,
                    isBuiltIn = e.IsBuiltIn,
                    permittedIframeUrls = extensions.GetApp(e.AppId)?.PermittedIframeUrls ?? [],
                    bundleUrl = $"/_sim/extensions/bundle/{Uri.EscapeDataString(e.AppId)}/{Uri.EscapeDataString(e.Uid)}"
                })
            });
        });
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    internal sealed record ClockSetRequest(DateTimeOffset? Timestamp);
    internal sealed record ClockAdvanceRequest(double Seconds = 0, double Minutes = 0, double Hours = 0, double Days = 0);
    internal sealed record RateLimitUpdateRequest(bool? Enabled, int? BurstLimit, int? BurstWindowMs, int? DailyLimit);
}
