using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Extensions;
using DamianH.HubSpot.MockServer.Webhooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace DamianH.HubSpot.MockServer;

public class SimulatorPhase7ExtensionsTests
{
    [Fact]
    public async Task ManifestDiscovery_LoadsHsMetaFiles_NormalizesObjectTypes_AndServesBundle()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"hs-ext-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempDir, "app-hsmeta.json"), """
                {
                  "uid": "acme-billing-app",
                  "type": "app",
                  "config": {
                    "name": "Acme Billing",
                    "permittedUrls": {
                      "fetch": ["https://billing.acme.test"]
                    }
                  }
                }
                """, TestContext.Current.CancellationToken);

            await File.WriteAllTextAsync(Path.Combine(tempDir, "billing-card-hsmeta.json"), """
                {
                  "uid": "billing-card",
                  "type": "card",
                  "config": {
                    "name": "Billing Card",
                    "location": "crm.record.tab",
                    "entrypoint": "billing-card.js",
                    "objectTypes": ["CONTACT", "DEAL"]
                  }
                }
                """, TestContext.Current.CancellationToken);

            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "billing-card.js"),
                "hubspot.extend(() => h('Text', {}, ['Hello Billing']));",
                TestContext.Current.CancellationToken);

            await using var server = await HubSpotMockServer.StartNew(opts =>
            {
                opts.ExtensionsDirectory = tempDir;
            });

            using var http = new HttpClient { BaseAddress = server.Uri };

            var list = await http.GetFromJsonAsync<JsonElement>("/_sim/extensions?location=crm.record.tab&objectTypeId=0-1", TestContext.Current.CancellationToken);
            var exts = list.GetProperty("extensions").EnumerateArray().ToList();
            exts.Any(e => e.GetProperty("appId").GetString() == "acme-billing-app" && e.GetProperty("uid").GetString() == "billing-card").ShouldBeTrue();

            // Company (0-2) should NOT match CONTACT/DEAL card
            var compList = await http.GetFromJsonAsync<JsonElement>("/_sim/extensions?location=crm.record.tab&objectTypeId=0-2", TestContext.Current.CancellationToken);
            compList.GetProperty("extensions").EnumerateArray()
                .Any(e => e.GetProperty("uid").GetString() == "billing-card").ShouldBeFalse();

            var bundle = await http.GetStringAsync("/_sim/extensions/bundle/acme-billing-app/billing-card", TestContext.Current.CancellationToken);
            bundle.ShouldContain("Hello Billing");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task HubSpotFetchProxy_EnforcesAllowlist_StripsHeaders_SignsV3_AndRetries5xx()
    {
        var receivedHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var receivedQuery = string.Empty;
        var receivedUri = string.Empty;
        var receivedBody = string.Empty;
        var attemptCount = 0;

        var upstreamBuilder = WebApplication.CreateBuilder([]);
        upstreamBuilder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        await using var upstream = upstreamBuilder.Build();

        upstream.MapPost("/api/ping", async (HttpContext ctx) =>
        {
            var attempt = Interlocked.Increment(ref attemptCount);
            if (attempt == 1)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            receivedHeaders.Clear();
            foreach (var h in ctx.Request.Headers)
            {
                receivedHeaders[h.Key] = h.Value.ToString();
            }
            receivedQuery = ctx.Request.QueryString.Value ?? string.Empty;
            receivedUri = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.Path}{ctx.Request.QueryString}";
            using var reader = new StreamReader(ctx.Request.Body);
            receivedBody = await reader.ReadToEndAsync();

            ctx.Response.Headers["X-Secret-Upstream-Header"] = "must-be-stripped";
            return Results.Ok(new { pong = true, attempt });
        });

        await upstream.StartAsync(TestContext.Current.CancellationToken);
        var upstreamBase = upstream.Urls.First();

        await using var server = await HubSpotMockServer.StartNew(opts => opts.PortalId = 778899);
        const string clientSecret = "ext-super-secret";

        server.Extensions.RegisterApp(new UiExtensionApp
        {
            AppId = "strict-app",
            Uid = "strict-app",
            Name = "Strict App",
            ClientSecret = clientSecret,
            PermittedFetchUrls = [upstreamBase],
            AllowLocalhostFetch = false
        });

        using var http = new HttpClient { BaseAddress = server.Uri };

        // 1. Disallowed URL returns 403 with X-HubSpot-Fetch-Error-Source: proxy
        var blocked = await http.PostAsJsonAsync("/_sim/extensions/proxy", new
        {
            appId = "strict-app",
            url = "https://evil.example.net/steal",
            method = "GET"
        }, TestContext.Current.CancellationToken);

        blocked.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        blocked.Headers.GetValues("X-HubSpot-Fetch-Error-Source").First().ShouldBe("proxy");

        // 2. Oversized request body (> 1 MB) returns 413 with proxy error source
        var tooBig = await http.PostAsJsonAsync("/_sim/extensions/proxy", new
        {
            appId = "strict-app",
            url = $"{upstreamBase}/api/ping",
            method = "POST",
            body = new string('x', ExtensionFetchProxy.MaxBodyBytes + 10)
        }, TestContext.Current.CancellationToken);
        tooBig.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);

        // 3. Permitted URL succeeds on retry after initial 503, strips custom headers except Authorization, signs v3
        var okResp = await http.PostAsJsonAsync("/_sim/extensions/proxy", new
        {
            appId = "strict-app",
            extensionUid = "ping-card",
            url = $"{upstreamBase}/api/ping",
            method = "POST",
            headers = new Dictionary<string, string>
            {
                ["Authorization"] = "Bearer keep-me",
                ["X-Custom-Blocked"] = "strip-me"
            },
            body = "{\"hello\":\"world\"}",
            userId = "42",
            userEmail = "alice@acme.test"
        }, TestContext.Current.CancellationToken);

        okResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var envelope = await okResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        envelope.GetProperty("ok").GetBoolean().ShouldBeTrue();
        envelope.GetProperty("status").GetInt32().ShouldBe(200);
        envelope.GetProperty("body").GetString()!.ShouldContain("\"attempt\":2");

        attemptCount.ShouldBe(2);
        receivedHeaders["Authorization"].ShouldBe("Bearer keep-me");
        receivedHeaders.ContainsKey("X-Custom-Blocked").ShouldBeFalse();
        receivedQuery.ShouldContain("portalId=778899");
        receivedQuery.ShouldContain("appId=strict-app");
        receivedQuery.ShouldContain("userId=42");

        WebhookSignatureV3.Verify(
            clientSecret,
            "POST",
            receivedUri,
            receivedBody,
            receivedHeaders["X-HubSpot-Request-Timestamp"],
            receivedHeaders["X-HubSpot-Signature-v3"]).ShouldBeTrue();

        // 4. Logs are inspectable via /_sim/extensions/logs
        var logs = await http.GetFromJsonAsync<JsonElement>("/_sim/extensions/logs", TestContext.Current.CancellationToken);
        logs.GetProperty("results").GetArrayLength().ShouldBeGreaterThanOrEqualTo(3);

        await upstream.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task LegacyCrmCardProxy_FetchesCardFromRegisteredEndpoint_WithPropertiesAndV3Signature()
    {
        var receivedEmailParam = string.Empty;
        var hasV3Sig = false;

        var upstreamBuilder = WebApplication.CreateBuilder([]);
        upstreamBuilder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        await using var upstream = upstreamBuilder.Build();

        upstream.MapGet("/legacy-card", (HttpContext ctx) =>
        {
            receivedEmailParam = ctx.Request.Query["email"].ToString();
            hasV3Sig = ctx.Request.Headers.ContainsKey("X-HubSpot-Signature-v3");
            return Results.Ok(new
            {
                results = new[]
                {
                    new { objectId = 999, title = "Invoice #INV-1001", properties = new[] { new { label = "Status", value = "Paid" } } }
                }
            });
        });

        await upstream.StartAsync(TestContext.Current.CancellationToken);
        var cardUrl = $"{upstream.Urls.First()}/legacy-card";

        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        // Create a contact
        var createResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "legacy@acme.test", firstname = "Legacy" }
        }, TestContext.Current.CancellationToken);
        var contactId = (await createResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("id").GetString()!;

        // Register a legacy CRM card via HubSpot CRM Extensions Cards API
        var cardResp = await http.PostAsJsonAsync("/crm/v3/extensions/cards/app-123", new
        {
            title = "Billing Invoices",
            fetch = new
            {
                targetUrl = cardUrl,
                objectTypes = new[]
                {
                    new { name = "contacts", propertiesToSend = new[] { "email" } }
                }
            }
        }, TestContext.Current.CancellationToken);
        cardResp.EnsureSuccessStatusCode();

        // Simulator UI fetches legacy cards for the contact
        var cards = await http.GetFromJsonAsync<JsonElement>(
            $"/_sim/extensions/legacy-cards?objectTypeId=0-1&objectId={contactId}",
            TestContext.Current.CancellationToken);

        var list = cards.GetProperty("results").EnumerateArray().ToList();
        list.Count.ShouldBe(1);
        list[0].GetProperty("ok").GetBoolean().ShouldBeTrue();
        list[0].GetProperty("title").GetString().ShouldBe("Billing Invoices");
        list[0].GetProperty("data").GetProperty("results")[0].GetProperty("title").GetString().ShouldBe("Invoice #INV-1001");

        receivedEmailParam.ShouldBe("legacy@acme.test");
        hasV3Sig.ShouldBeTrue();

        await upstream.StopAsync(TestContext.Current.CancellationToken);
    }
}
