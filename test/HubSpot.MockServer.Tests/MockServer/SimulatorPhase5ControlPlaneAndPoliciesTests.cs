using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DamianH.HubSpot.MockServer;

namespace DamianH.HubSpot.Tests.MockServer;

public class SimulatorPhase5ControlPlaneAndPoliciesTests
{
    [Fact]
    public async Task Rate_limiter_returns_429_with_headers_and_refills_on_clock_advance()
    {
        await using var server = await HubSpotMockServer.StartNew(opts =>
        {
            opts.EnableRateLimiting = true;
            opts.RateLimitBurstMax = 2;
            opts.RateLimitBurstIntervalMs = 10_000;
            opts.RateLimitDailyMax = 100;
        });

        server.Clock.Freeze(new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero));
        using var http = new HttpClient { BaseAddress = server.Uri };

        var r1 = await http.GetAsync("/crm/v3/objects/contacts");
        r1.StatusCode.ShouldBe(HttpStatusCode.OK);
        r1.Headers.GetValues("X-HubSpot-RateLimit-Max").Single().ShouldBe("2");
        r1.Headers.GetValues("X-HubSpot-RateLimit-Remaining").Single().ShouldBe("1");

        var r2 = await http.GetAsync("/crm/v3/objects/contacts");
        r2.StatusCode.ShouldBe(HttpStatusCode.OK);
        r2.Headers.GetValues("X-HubSpot-RateLimit-Remaining").Single().ShouldBe("0");

        var r3 = await http.GetAsync("/crm/v3/objects/contacts");
        r3.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        r3.Headers.Contains("Retry-After").ShouldBeTrue();
        var errJson = await r3.Content.ReadAsStringAsync();
        errJson.ShouldContain("RATE_LIMIT");

        // Control plane /_sim must bypass rate limits
        var health = await http.GetAsync("/_sim/health");
        health.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Advance clock past burst window -> refilled!
        var adv = await http.PostAsJsonAsync("/_sim/clock/advance", new { seconds = 11 });
        adv.StatusCode.ShouldBe(HttpStatusCode.OK);

        var r4 = await http.GetAsync("/crm/v3/objects/contacts");
        r4.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Fault_injection_returns_configured_status_and_decrements_remaining_count()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var createRule = await http.PostAsJsonAsync("/_sim/policies/faults", new
        {
            pathPattern = "/crm/v3/objects/contacts*",
            method = "GET",
            statusCode = 503,
            errorMessage = "Simulated outage",
            remainingCount = 1,
            enabled = true
        });
        createRule.StatusCode.ShouldBe(HttpStatusCode.Created);

        var first = await http.GetAsync("/crm/v3/objects/contacts");
        first.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await first.Content.ReadAsStringAsync()).ShouldContain("Simulated outage");

        // Second request succeeds because remainingCount reached 0
        var second = await http.GetAsync("/crm/v3/objects/contacts");
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Seed_catalog_and_control_plane_snapshot_roundtrip_preserve_portal_state()
    {
        await using var server = await HubSpotMockServer.StartNew(opts => opts.SeedPreset = "saas-crm");
        using var http = new HttpClient { BaseAddress = server.Uri };

        var metaResp = await http.GetFromJsonAsync<JsonElement>("/_sim/ui/metadata");
        metaResp.GetProperty("portalId").GetInt64().ShouldBe(12345678);
        var objectTypes = metaResp.GetProperty("objectTypes").EnumerateArray().ToList();
        var contactsMeta = objectTypes.Single(o => o.GetProperty("objectTypeId").GetString() == "0-1");
        contactsMeta.GetProperty("recordCount").GetInt32().ShouldBeGreaterThanOrEqualTo(6);

        var dealsMeta = objectTypes.Single(o => o.GetProperty("objectTypeId").GetString() == "0-3");
        dealsMeta.GetProperty("recordCount").GetInt32().ShouldBeGreaterThanOrEqualTo(5);

        // Export snapshot
        var snapshotJson = await http.GetStringAsync("/_sim/snapshot");
        snapshotJson.ShouldContain("objectTypeRegistry");
        snapshotJson.ShouldContain("crmRecords");
        snapshotJson.ShouldContain("workflows");

        // Reset to empty
        var resetResp = await http.PostAsync("/_sim/reset", null);
        resetResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var afterReset = await http.GetFromJsonAsync<JsonElement>("/_sim/health");
        afterReset.GetProperty("totalRecords").GetInt32().ShouldBe(0);

        // Import snapshot back -> records restored
        using var content = new StringContent(snapshotJson, Encoding.UTF8, "application/json");
        var importResp = await http.PostAsync("/_sim/snapshot", content);
        importResp.StatusCode.ShouldBe(HttpStatusCode.OK);

        var afterImport = await http.GetFromJsonAsync<JsonElement>("/_sim/health");
        afterImport.GetProperty("totalRecords").GetInt32().ShouldBeGreaterThanOrEqualTo(15);
    }

    [Fact]
    public async Task Control_plane_sse_stream_delivers_live_domain_events()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var sseHttp = new HttpClient { BaseAddress = server.Uri };
        using var apiHttp = new HttpClient { BaseAddress = server.Uri };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        using var streamResp = await sseHttp.GetAsync(
            "/_sim/events/stream",
            HttpCompletionOption.ResponseHeadersRead,
            cts.Token);
        streamResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        streamResp.Content.Headers.ContentType?.MediaType.ShouldBe("text/event-stream");

        await using var stream = await streamResp.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);

        // Read initial connected event
        var line1 = await reader.ReadLineAsync(cts.Token);
        line1.ShouldBe("event: connected");
        _ = await reader.ReadLineAsync(cts.Token); // data
        _ = await reader.ReadLineAsync(cts.Token); // blank

        // Trigger a contact creation via HTTP API
        var createResp = await apiHttp.PostAsJsonAsync(
            "/crm/v3/objects/contacts",
            new { properties = new { email = "sse@example.com", firstname = "Stream" } },
            cts.Token);
        createResp.StatusCode.ShouldBe(HttpStatusCode.Created);

        // Expect domain_event frame over SSE
        var eventLine = await reader.ReadLineAsync(cts.Token);
        eventLine.ShouldBe("event: domain_event");
        var dataLine = await reader.ReadLineAsync(cts.Token);
        dataLine.ShouldNotBeNull();
        dataLine.ShouldContain("record.created");

        await cts.CancelAsync();
    }
}
