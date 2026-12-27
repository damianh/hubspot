using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Commands;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Events;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Webhooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DamianH.HubSpot.MockServer;

public class SimulatorCorePhases1To3Tests
{
    [Fact]
    public async Task ObjectTypeRegistry_resolves_aliases_and_enforces_strict_validation()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        server.Registry.TryResolveObjectTypeId("contacts", out var contactId).ShouldBeTrue();
        contactId.ShouldBe("0-1");
        server.Registry.TryResolveObjectTypeId("0-3", out var dealId).ShouldBeTrue();
        dealId.ShouldBe("0-3");
        server.Registry.TryResolveObjectTypeId("deals", out var dealId2).ShouldBeTrue();
        dealId2.ShouldBe("0-3");

        // Unknown property rejected with 400 VALIDATION_ERROR
        var badPropResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { nonexistent_field = "oops" }
        });
        badPropResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var badPropBody = await badPropResp.Content.ReadFromJsonAsync<JsonElement>();
        badPropBody.GetProperty("category").GetString().ShouldBe("VALIDATION_ERROR");

        // Invalid number rejected
        var badNumResp = await http.PostAsJsonAsync("/crm/v3/objects/deals", new
        {
            properties = new { dealname = "Acme", amount = "not-a-number" }
        });
        badNumResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Read-only system property rejected
        var readOnlyResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "a@b.com", hs_object_id = "999" }
        });
        readOnlyResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Valid write succeeds and can be read via canonical 0-1 or alias contacts
        var okResp = await http.PostAsJsonAsync("/crm/v3/objects/0-1", new
        {
            properties = new { email = "ada@example.com", firstname = "Ada" }
        });
        okResp.StatusCode.ShouldBe(HttpStatusCode.Created);
        var created = await okResp.Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetString()!;

        var viaAlias = await http.GetFromJsonAsync<JsonElement>($"/crm/v3/objects/contacts/{id}?properties=email,firstname");
        viaAlias.GetProperty("properties").GetProperty("email").GetString().ShouldBe("ada@example.com");
    }

    [Fact]
    public async Task Temporal_property_history_tracks_attribution_and_clock_and_roundtrips_snapshot()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var t0 = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
        server.Clock.Freeze(t0);

        var createResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "grace@example.com", lifecyclestage = "lead" }
        });
        createResp.EnsureSuccessStatusCode();
        var id = (await createResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        server.Clock.Advance(TimeSpan.FromHours(2));
        using var uiPatch = new HttpRequestMessage(HttpMethod.Patch, $"/crm/v3/objects/contacts/{id}")
        {
            Content = JsonContent.Create(new { properties = new { lifecyclestage = "customer" } })
        };
        uiPatch.Headers.Add("X-HubSpot-Sim-Source", "CRM_UI");
        (await http.SendAsync(uiPatch)).EnsureSuccessStatusCode();

        var withHistory = await http.GetFromJsonAsync<JsonElement>(
            $"/crm/v3/objects/contacts/{id}?propertiesWithHistory=lifecyclestage");
        var hist = withHistory.GetProperty("propertiesWithHistory").GetProperty("lifecyclestage");
        hist.GetArrayLength().ShouldBe(2);
        hist[0].GetProperty("value").GetString().ShouldBe("customer");
        hist[0].GetProperty("sourceType").GetString().ShouldBe("CRM_UI");
        hist[1].GetProperty("value").GetString().ShouldBe("lead");
        hist[1].GetProperty("sourceType").GetString().ShouldBe("API");

        // Snapshot export -> reset -> import restores full state & history
        var snapshotJson = server.Portal.ExportJson();
        server.Portal.Reset();
        server.Records.TryGet("0-1", id).ShouldBeNull();

        server.Portal.ImportJson(snapshotJson);
        var restored = server.Records.TryGet("0-1", id);
        restored.ShouldNotBeNull();
        restored!.Properties["lifecyclestage"].ShouldBe("customer");
        restored.PropertyHistory["lifecyclestage"].Count.ShouldBe(2);
    }

    [Fact]
    public async Task AssociationGraph_handles_reciprocals_primary_cardinality_inline_create_and_merge()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var c1 = (await (await http.PostAsJsonAsync("/crm/v3/objects/companies", new { properties = new { name = "Acme" } }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var c2 = (await (await http.PostAsJsonAsync("/crm/v3/objects/companies", new { properties = new { name = "Globex" } }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        // Create contact with inline primary association (typeId=1 contact_to_company)
        var contactResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "linus@example.com" },
            associations = new[]
            {
                new
                {
                    to = new { id = c1 },
                    types = new[] { new { associationCategory = "HUBSPOT_DEFINED", associationTypeId = 1 } }
                }
            }
        });
        contactResp.EnsureSuccessStatusCode();
        var contactId = (await contactResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        // GET ?associations=companies returns associated company
        var got = await http.GetFromJsonAsync<JsonElement>($"/crm/v3/objects/contacts/{contactId}?associations=companies");
        got.GetProperty("associations").GetProperty("companies").GetProperty("results")[0].GetProperty("id").GetString().ShouldBe(c1);

        // Reciprocal exists on company side (typeId=2)
        var companyToContacts = server.Associations.GetAssociations("0-2", c1, "0-1");
        companyToContacts.ShouldContain(e => e.ToObjectId == contactId && e.TypeId == 2);

        // Assigning second primary company demotes first primary to unlabeled (279)
        server.Associations.Create("0-1", contactId, "0-2", c2, 1, "HUBSPOT_DEFINED");
        var edges = server.Associations.GetAssociations("0-1", contactId, "0-2");
        edges.Count(e => e.IsPrimary).ShouldBe(1);
        edges.Single(e => e.IsPrimary).ToObjectId.ShouldBe(c2);

        // Merge second contact into first contact re-points associations
        var secondaryContactId = (await (await http.PostAsJsonAsync("/crm/v3/objects/contacts", new { properties = new { email = "dup@example.com", phone = "555-9999" } }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var dealId = (await (await http.PostAsJsonAsync("/crm/v3/objects/deals", new { properties = new { dealname = "Big Deal", amount = "9000" } }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        server.Associations.Create("0-3", dealId, "0-1", secondaryContactId, 3, "HUBSPOT_DEFINED");

        var mergeResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts/merge", new
        {
            primaryObjectId = contactId,
            objectIdToMerge = secondaryContactId
        });
        mergeResp.EnsureSuccessStatusCode();

        server.Associations.GetAssociations("0-1", contactId, "0-3").ShouldContain(e => e.ToObjectId == dealId);
        server.Records.TryGet("0-1", secondaryContactId).ShouldBeNull();
    }

    [Fact]
    public async Task FilterCompiler_supports_numeric_multiselect_between_and_or_filterGroups()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        server.Registry.CreateProperty(
            "0-1", "segment_tags", "Segment Tags", "enumeration", "checkbox",
            options:
            [
                new() { Value = "vip", Label = "VIP" },
                new() { Value = "beta", Label = "Beta" },
                new() { Value = "churn", Label = "Churn" }
            ]);

        await http.PostAsJsonAsync("/crm/v3/objects/deals", new { properties = new { dealname = "Small", amount = "500" } });
        await http.PostAsJsonAsync("/crm/v3/objects/deals", new { properties = new { dealname = "Medium", amount = "5000" } });
        await http.PostAsJsonAsync("/crm/v3/objects/deals", new { properties = new { dealname = "Huge", amount = "50000" } });

        // Numeric BETWEEN (5000 > 500 numerically, even though "5000" < "500" lexicographically!)
        var searchResp = await http.PostAsJsonAsync("/crm/v3/objects/deals/search", new
        {
            filterGroups = new[]
            {
                new
                {
                    filters = new[]
                    {
                        new { propertyName = "amount", @operator = "BETWEEN", value = "1000", highValue = "10000" }
                    }
                }
            }
        });
        searchResp.EnsureSuccessStatusCode();
        var body = await searchResp.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("total").GetInt32().ShouldBe(1);
        body.GetProperty("results")[0].GetProperty("properties").GetProperty("dealname").GetString().ShouldBe("Medium");

        // Multi-select CONTAINS_TOKEN on `;`-delimited values
        await http.PostAsJsonAsync("/crm/v3/objects/contacts", new { properties = new { email = "vip@example.com", segment_tags = "vip;beta" } });
        await http.PostAsJsonAsync("/crm/v3/objects/contacts", new { properties = new { email = "other@example.com", segment_tags = "churn" } });

        var tagSearch = await http.PostAsJsonAsync("/crm/v3/objects/contacts/search", new
        {
            filterGroups = new[]
            {
                new
                {
                    filters = new[]
                    {
                        new { propertyName = "segment_tags", @operator = "CONTAINS_TOKEN", value = "beta" }
                    }
                }
            }
        });
        var tagBody = await tagSearch.Content.ReadFromJsonAsync<JsonElement>();
        tagBody.GetProperty("total").GetInt32().ShouldBe(1);
        tagBody.GetProperty("results")[0].GetProperty("properties").GetProperty("email").GetString().ShouldBe("vip@example.com");
    }

    [Fact]
    public async Task WebhookDeliveryService_signs_v3_HMAC_logs_to_outbox_and_supports_replay()
    {
        var receivedHeaders = new List<(string? Sig, string? Ts, string Body)>();
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Start tiny local webhook receiver
        var receiverBuilder = WebApplication.CreateBuilder([]);
        receiverBuilder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var receiver = receiverBuilder.Build();
        receiver.MapPost("/hook", async (HttpRequest req) =>
        {
            using var reader = new StreamReader(req.Body);
            var body = await reader.ReadToEndAsync();
            receivedHeaders.Add((
                req.Headers["X-HubSpot-Signature-v3"].FirstOrDefault(),
                req.Headers["X-HubSpot-Request-Timestamp"].FirstOrDefault(),
                body));
            tcs.TrySetResult(true);
            return Results.Ok();
        });
        await receiver.StartAsync();

        try
        {
            var hookUrl = $"{receiver.Urls.First()}/hook";
            const string secret = "test-v3-secret";
            await using var server = await HubSpotMockServer.StartNew(opts => opts.WebhookClientSecret = secret);
            using var http = new HttpClient { BaseAddress = server.Uri };

            // Configure webhook settings + subscription
            (await http.PutAsJsonAsync("/webhooks/v3/42/settings", new
            {
                targetUrl = hookUrl,
                throttling = new { maxConcurrentRequests = 10, period = "SECONDLY" }
            })).EnsureSuccessStatusCode();

            (await http.PostAsJsonAsync("/webhooks/v3/42/subscriptions", new
            {
                eventType = "contact.creation",
                active = true
            })).EnsureSuccessStatusCode();

            // Trigger creation via CRM API
            (await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
            {
                properties = new { email = "hook@example.com" }
            })).EnsureSuccessStatusCode();

            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            receivedHeaders.Count.ShouldBeGreaterThanOrEqualTo(1);

            var (sig, ts, payloadBody) = receivedHeaders[0];
            sig.ShouldNotBeNullOrWhiteSpace();
            ts.ShouldNotBeNullOrWhiteSpace();

            var expectedSig = WebhookSignatureV3.Compute(secret, "POST", hookUrl, payloadBody, ts!);
            sig.ShouldBe(expectedSig);

            // Outbox logged delivery (wait briefly for async HTTP response completion) & supports replay
            var deadline = DateTime.UtcNow.AddSeconds(5);
            IReadOnlyList<WebhookDeliveryLogEntry> deliveries;
            while ((deliveries = server.Outbox.GetWebhookDeliveries()).Count == 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25);
            }
            deliveries.Count.ShouldBeGreaterThanOrEqualTo(1);
            deliveries[0].Succeeded.ShouldBeTrue();

            var deliverySvc = server.Services.GetRequiredService<WebhookDeliveryService>();
            var replayed = await deliverySvc.ReplayAsync(deliveries[0].DeliveryId);
            replayed.ShouldNotBeNull();
            replayed!.Succeeded.ShouldBeTrue();
            receivedHeaders.Count.ShouldBeGreaterThanOrEqualTo(2);
        }
        finally
        {
            await receiver.StopAsync();
            await receiver.DisposeAsync();
        }
    }

    [Fact]
    public async Task DomainEventBus_enforces_causation_depth_guard()
    {
        await using var server = await HubSpotMockServer.StartNew(opts => opts.MaxCausationDepth = 3);
        var seenDepths = new List<int>();
        var subscriber = new RecursiveSubscriber(server.Events, seenDepths);
        server.Events.RegisterSubscriber(subscriber);

        server.Events.Publish("loop.test", ChangeAttribution.Api);

        // Depth 0 -> 1 -> 2, depth 3 stops dispatching
        seenDepths.Max().ShouldBeLessThan(3);
    }

    private sealed class RecursiveSubscriber(DomainEventBus bus, List<int> depths) : IDomainEventSubscriber
    {
        public int Order => 1;

        public void OnEvent(DomainEvent domainEvent, EventDispatchContext context)
        {
            if (domainEvent.EventType != "loop.test") return;
            depths.Add(domainEvent.Depth);
            bus.Publish(
                "loop.test",
                ChangeAttribution.Api,
                correlationId: context.CorrelationId,
                causationId: domainEvent.EventId,
                depth: domainEvent.Depth + 1);
        }
    }
}
