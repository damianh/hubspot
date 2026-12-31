using System.Net;
using System.Net.Http.Headers;
using DamianH.HubSpot.KiotaClient.V202609.CRM;
using DamianH.HubSpot.KiotaClient.V3.CRM;
using DamianH.HubSpot.KiotaClient.V3.CRM.Contacts;
using DamianH.HubSpot.KiotaClient.V3.CRM.Contacts.Models;
using DamianH.HubSpot.KiotaClient.V3.CRM.Models;
using DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection;
using DamianH.HubSpot.MockServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ContactsV202609 = DamianH.HubSpot.KiotaClient.V202609.CRM.Contacts.HubSpotCRMContactsClient;

namespace DamianH.HubSpot.Aspire;

public class HubSpotDependencyInjectionTests
{
    [Fact]
    public void GeneratedRegistrations_SupportMultipleVersionsWithoutDuplicateServices()
    {
        var services = new ServiceCollection()
            .AddHubSpotClient(options => options.BaseUrl = new("https://example.test"))
            .AddHubSpotCRMContactsClientV3()
            .AddHubSpotCRMContactsClientV202609()
            .AddHubSpotCRMContactsClientV3();

        using var provider = services.BuildServiceProvider();
        provider.GetServices<HubSpotCRMContactsClient>().Count().ShouldBe(1);
        provider.GetServices<ContactsV202609>().Count().ShouldBe(1);
    }

    [Fact]
    public void ApplyConnectionString_ParsesBareUri_AndKeyValuePairs_AndRejectsInvalidUri()
    {
        var bareOptions = new HubSpotClientOptions();
        bareOptions.ApplyConnectionString("http://localhost:8080");
        bareOptions.BaseUrl.ShouldBe(new Uri("http://localhost:8080"));
        bareOptions.AccessToken.ShouldBeNull();

        var kvOptions = new HubSpotClientOptions();
        kvOptions.ApplyConnectionString("Endpoint=https://sandbox.hubapi.test:8443;AccessToken=pat-na1-abc=def==");
        kvOptions.BaseUrl.ShouldBe(new Uri("https://sandbox.hubapi.test:8443"));
        kvOptions.AccessToken.ShouldBe("pat-na1-abc=def==");

        var aliasOptions = new HubSpotClientOptions();
        aliasOptions.ApplyConnectionString("BaseUrl=http://127.0.0.1:9999;ApiKey=my-key");
        aliasOptions.BaseUrl.ShouldBe(new Uri("http://127.0.0.1:9999"));
        aliasOptions.AccessToken.ShouldBe("my-key");

        var invalidOptions = new HubSpotClientOptions();
        Should.Throw<FormatException>(() => invalidOptions.ApplyConnectionString("Endpoint=not a valid uri"));
    }

    [Fact]
    public void AddHubSpotClient_BindsSection_OverridesWithConnectionString_AndAppliesCallbackLast()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["HubSpot:BaseUrl"] = "https://section.hubapi.test",
                ["HubSpot:AccessToken"] = "section-token",
                ["ConnectionStrings:hubspot"] = "Endpoint=http://localhost:12345;AccessToken=conn-token"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddHubSpotClient(config, configure: o => o.HealthCheckPath = "/_sim/health");

        using var sp = services.BuildServiceProvider();
        var options = sp.GetRequiredService<IOptionsMonitor<HubSpotClientOptions>>().Get("__default");

        options.BaseUrl.ShouldBe(new Uri("http://localhost:12345"));
        options.AccessToken.ShouldBe("conn-token");
        options.HealthCheckPath.ShouldBe("/_sim/health");
    }

    [Fact]
    public void AddHubSpotClient_BareUriConnectionString_ClearsPreboundAccessToken_UnlessCallbackOverrides()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["HubSpot:BaseUrl"] = "https://api.hubapi.com",
                ["HubSpot:AccessToken"] = "pat-prod-secret",
                ["ConnectionStrings:hubspot"] = "http://localhost:5055"
            })
            .Build();

        var anonymousServices = new ServiceCollection();
        anonymousServices.AddHubSpotClient(config);

        using (var sp = anonymousServices.BuildServiceProvider())
        {
            var options = sp.GetRequiredService<IOptionsMonitor<HubSpotClientOptions>>().Get("__default");
            options.BaseUrl.ShouldBe(new Uri("http://localhost:5055"));
            options.AccessToken.ShouldBeNull();
        }

        var overrideServices = new ServiceCollection();
        overrideServices.AddHubSpotClient(config, configure: o => o.AccessToken = "sim-explicit-token");

        using (var sp = overrideServices.BuildServiceProvider())
        {
            var options = sp.GetRequiredService<IOptionsMonitor<HubSpotClientOptions>>().Get("__default");
            options.BaseUrl.ShouldBe(new Uri("http://localhost:5055"));
            options.AccessToken.ShouldBe("sim-explicit-token");
        }
    }

    [Fact]
    public void AddHubSpotClient_EndpointOnlyConnectionString_ClearsPreboundAccessToken_UnlessCallbackOverrides()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["HubSpot:BaseUrl"] = "https://api.hubapi.com",
                ["HubSpot:AccessToken"] = "pat-prod-secret",
                ["ConnectionStrings:hubspot"] = "Endpoint=http://localhost:5055"
            })
            .Build();

        var anonymousServices = new ServiceCollection();
        anonymousServices.AddHubSpotClient(config);

        using (var sp = anonymousServices.BuildServiceProvider())
        {
            var options = sp.GetRequiredService<IOptionsMonitor<HubSpotClientOptions>>().Get("__default");
            options.BaseUrl.ShouldBe(new Uri("http://localhost:5055"));
            options.AccessToken.ShouldBeNull();
        }

        var overrideServices = new ServiceCollection();
        overrideServices.AddHubSpotClient(config, configure: o => o.AccessToken = "sim-explicit-token");

        using (var sp = overrideServices.BuildServiceProvider())
        {
            var options = sp.GetRequiredService<IOptionsMonitor<HubSpotClientOptions>>().Get("__default");
            options.BaseUrl.ShouldBe(new Uri("http://localhost:5055"));
            options.AccessToken.ShouldBe("sim-explicit-token");
        }
    }

    [Fact]
    public async Task AddHubSpotClient_AndTypedApiClient_PerformsCrudAgainstMockServer()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await HubSpotMockServer.StartNew();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:hubspot"] = $"Endpoint={server.Uri}"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddHubSpotClient(config);
        services.AddHubSpotCRMContactsClientV3();

        await using var sp = services.BuildServiceProvider();

        var contacts = sp.GetRequiredService<HubSpotCRMContactsClient>();
        var created = await contacts.Crm.V3.Objects.Contacts.PostAsync(
            new SimplePublicObjectInputForCreate
            {
                Properties = new SimplePublicObjectInputForCreate_properties
                {
                    AdditionalData = new Dictionary<string, object>
                    {
                        ["email"] = "di.test@example.com",
                        ["firstname"] = "Ada"
                    }
                }
            },
            cancellationToken: ct);

        created.ShouldNotBeNull();
        created.Id.ShouldNotBeNullOrEmpty();

        // Also verify resolving via IHubSpotClientFactory
        var factory = sp.GetRequiredService<IHubSpotClientFactory>();
        var factoryContacts = factory.Create<HubSpotCRMContactsClient>();
        var fetched = await factoryContacts.Crm.V3.Objects.Contacts[created.Id].GetAsync(cancellationToken: ct);

        fetched.ShouldNotBeNull();
        fetched.Properties!.AdditionalData.ShouldContainKeyAndValue("email", "di.test@example.com");
    }

    [Fact]
    public async Task AddHubSpotClient_WithAccessToken_SendsBearerAuthorizationHeader()
    {
        var ct = TestContext.Current.CancellationToken;
        AuthenticationHeaderValue? capturedAuth = null;

        var handler = new CapturingHttpMessageHandler(req =>
        {
            capturedAuth = req.Headers.Authorization;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"results":[]}""", System.Text.Encoding.UTF8, "application/json")
            };
        });

        var services = new ServiceCollection();
        services.AddHubSpotClient(options =>
        {
            options.BaseUrl = new Uri("https://api.hubspot.local");
            options.AccessToken = "pat-na1-secret-token";
        });
        services.AddHubSpotApiClient<HubSpotCRMContactsClient>();
        services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(() => handler));

        await using var sp = services.BuildServiceProvider();
        var contacts = sp.GetRequiredService<HubSpotCRMContactsClient>();
        await contacts.Crm.V3.Objects.Contacts.GetAsync(cancellationToken: ct);

        capturedAuth.ShouldNotBeNull();
        capturedAuth.Scheme.ShouldBe("Bearer");
        capturedAuth.Parameter.ShouldBe("pat-na1-secret-token");
    }

    [Fact]
    public async Task AddKeyedHubSpotClient_IsolatesMultiplePortals()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var usServer = await HubSpotMockServer.StartNew();
        await using var euServer = await HubSpotMockServer.StartNew();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:us"] = $"Endpoint={usServer.Uri}",
                ["ConnectionStrings:eu"] = $"Endpoint={euServer.Uri}"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddKeyedHubSpotClient("us", config);
        services.AddKeyedHubSpotCRMContactsClientV3("us");
        services.AddKeyedHubSpotClient("eu", config);
        services.AddKeyedHubSpotCRMContactsClientV3("eu");

        await using var sp = services.BuildServiceProvider();
        var usContacts = sp.GetRequiredKeyedService<HubSpotCRMContactsClient>("us");
        var euContacts = sp.GetRequiredKeyedService<HubSpotCRMContactsClient>("eu");

        await usContacts.Crm.V3.Objects.Contacts.PostAsync(
            new SimplePublicObjectInputForCreate
            {
                Properties = new SimplePublicObjectInputForCreate_properties
                {
                    AdditionalData = new Dictionary<string, object>
                    {
                        ["email"] = "us-only@example.com"
                    }
                }
            },
            cancellationToken: ct);

        var usList = await usContacts.Crm.V3.Objects.Contacts.GetAsync(cancellationToken: ct);
        var euList = await euContacts.Crm.V3.Objects.Contacts.GetAsync(cancellationToken: ct);

        var usEmails = usList!.Results!
            .Select(c => c.Properties!.AdditionalData.TryGetValue("email", out var e) ? e?.ToString() : null)
            .ToList();
        var euEmails = euList!.Results!
            .Select(c => c.Properties!.AdditionalData.TryGetValue("email", out var e) ? e?.ToString() : null)
            .ToList();

        usEmails.ShouldContain("us-only@example.com");
        euEmails.ShouldNotContain("us-only@example.com");
    }

    [Fact]
    public async Task AddHubSpotHealthCheck_ReportsHealthyWhenReachable_AndUnhealthyWhenDown()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await HubSpotMockServer.StartNew();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHubSpotClient(options =>
        {
            options.BaseUrl = server.Uri;
        });
        services.AddKeyedHubSpotClient("sim-health", options =>
        {
            options.BaseUrl = server.Uri;
            options.HealthCheckPath = "/_sim/health";
        });
        services.AddKeyedHubSpotClient("down", options =>
        {
            options.BaseUrl = new Uri("http://127.0.0.1:1");
        });

        services.AddHealthChecks()
            .AddHubSpotHealthCheck(name: "hubspot-default")
            .AddHubSpotHealthCheck(name: "hubspot-sim", serviceKey: "sim-health")
            .AddHubSpotHealthCheck(name: "hubspot-down", serviceKey: "down");

        await using var sp = services.BuildServiceProvider();
        var healthChecks = sp.GetRequiredService<HealthCheckService>();
        var report = await healthChecks.CheckHealthAsync(ct);

        report.Entries["hubspot-default"].Status.ShouldBe(HealthStatus.Healthy);
        report.Entries["hubspot-sim"].Status.ShouldBe(HealthStatus.Healthy);
        report.Entries["hubspot-down"].Status.ShouldBe(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task AddHubSpotClient_RestrictsBearerTokenToConfiguredBaseUrlHost()
    {
        var ct = TestContext.Current.CancellationToken;
        var seenAuthByHost = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        var handler = new CapturingHttpMessageHandler(req =>
        {
            seenAuthByHost[req.RequestUri!.Host] = req.Headers.Authorization?.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"results":[]}""", System.Text.Encoding.UTF8, "application/json")
            };
        });

        var services = new ServiceCollection();
        services.AddHubSpotClient(options =>
        {
            options.BaseUrl = new Uri("https://api.hubapi.com");
            options.AccessToken = "pat-secret-token";
        });
        services.AddHubSpotApiClient<HubSpotCRMContactsClient>();
        services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(() => handler));

        await using var sp = services.BuildServiceProvider();
        var contacts = sp.GetRequiredService<HubSpotCRMContactsClient>();

        await contacts.Crm.V3.Objects.Contacts.GetAsync(cancellationToken: ct);
        await contacts.Crm.V3.Objects.Contacts.WithUrl("https://untrusted.example.test/crm/v3/objects/contacts").GetAsync(cancellationToken: ct);

        seenAuthByHost["api.hubapi.com"].ShouldBe("Bearer pat-secret-token");
        seenAuthByHost["untrusted.example.test"].ShouldBeNull();
    }

    [Theory]
    [InlineData("https://status.example.net/health")]
    [InlineData("//status.example.net/health")]
    [InlineData("http://api.hubapi.com/health")]
    [InlineData("https://api.hubapi.com:8443/health")]
    [InlineData("https://user:pass@api.hubapi.com/health")]
    public async Task AddHubSpotHealthCheck_RejectsCrossOriginHealthCheckPath_WithoutSendingBearerToken(string maliciousPath)
    {
        var ct = TestContext.Current.CancellationToken;
        var requestsSent = 0;

        var handler = new CapturingHttpMessageHandler(_ =>
        {
            Interlocked.Increment(ref requestsSent);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHubSpotClient(options =>
        {
            options.BaseUrl = new Uri("https://api.hubapi.com");
            options.AccessToken = "pat-secret-token";
            options.HealthCheckPath = maliciousPath;
        });
        services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(() => handler));
        services.AddHealthChecks().AddHubSpotHealthCheck(name: "hubspot-origin-check");

        await using var sp = services.BuildServiceProvider();
        var healthChecks = sp.GetRequiredService<HealthCheckService>();
        var report = await healthChecks.CheckHealthAsync(ct);

        report.Entries["hubspot-origin-check"].Status.ShouldBe(HealthStatus.Unhealthy);
        requestsSent.ShouldBe(0);
    }

    private sealed class CapturingHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
