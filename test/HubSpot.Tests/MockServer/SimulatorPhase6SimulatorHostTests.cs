using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DamianH.HubSpot.Simulator;

namespace DamianH.HubSpot.MockServer;

public class SimulatorPhase6SimulatorHostTests
{
    [Fact]
    public void ParseArguments_ParsesCliFlags()
    {
        var parsed = SimulatorHostBuilder.ParseArguments(
        [
            "--port", "9091",
            "--seed", "empty",
            "--snapshot", "fixture.json",
            "--strict-validation", "false",
            "--rate-limit", "true",
            "--extensions", "./ext",
            "--portal-id", "424242"
        ]);

        parsed.Port.ShouldBe(9091);
        parsed.SeedPreset.ShouldBe("empty");
        parsed.SnapshotPath.ShouldBe("fixture.json");
        parsed.StrictValidation.ShouldBe(false);
        parsed.EnableRateLimiting.ShouldBe(true);
        parsed.ExtensionsDirectory.ShouldBe("./ext");
        parsed.PortalId.ShouldBe(424242);
    }

    [Fact]
    public async Task HostedSimulator_ServesBlazorShell_SeededMetadata_And_SpaFallbackRoutes_ExemptFromPolicies()
    {
        await using var app = SimulatorHostBuilder.BuildSimulatorApp(
            ["--port", "0", "--seed", "saas-crm", "--rate-limit", "true"],
            configureOverrides: opts =>
            {
                opts.RateLimitBurstMax = 1;
                opts.RateLimitDailyMax = 1;
            });

        await app.StartAsync(TestContext.Current.CancellationToken);
        var baseUrl = app.Urls.First();
        using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };

        // 1. Metadata endpoint returns seeded SaaS CRM objects and counts
        var metaResp = await http.GetAsync("/_sim/ui/metadata", TestContext.Current.CancellationToken);
        metaResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var metaJson = await metaResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        metaJson.GetProperty("portalId").GetInt64().ShouldBeGreaterThan(0);
        var objectTypes = metaJson.GetProperty("objectTypes").EnumerateArray().ToList();
        var contacts = objectTypes.First(o => o.GetProperty("objectTypeId").GetString() == "0-1");
        contacts.GetProperty("recordCount").GetInt32().ShouldBeGreaterThan(0);

        // 2. SPA routes bypass rate limiting even with burst max = 1
        var spaPaths = new[]
        {
            "/",
            "/objects/0-1/views/all/list",
            "/objects/0-3/views/all/board",
            "/lists",
            "/help-desk",
            "/automation/workflows",
            "/settings"
        };

        foreach (var path in spaPaths)
        {
            var resp = await http.GetAsync(path, TestContext.Current.CancellationToken);
            resp.StatusCode.ShouldNotBe(HttpStatusCode.TooManyRequests);
            // index.html is served when static web assets are present in output
            if (resp.StatusCode == HttpStatusCode.OK)
            {
                var html = await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                html.ShouldContain("HubSpot Simulator");
            }
        }

        // 3. HubSpot API endpoints DO enforce the burst rate limit (1st OK, 2nd 429)
        var api1 = await http.GetAsync("/crm/v3/objects/contacts", TestContext.Current.CancellationToken);
        api1.StatusCode.ShouldBe(HttpStatusCode.OK);
        var api2 = await http.GetAsync("/crm/v3/objects/contacts", TestContext.Current.CancellationToken);
        api2.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);

        await app.StopAsync(TestContext.Current.CancellationToken);
    }
}
