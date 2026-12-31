using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Eventing;
using DamianH.HubSpot.KiotaClient.V3.CRM.Contacts;
using DamianH.HubSpot.KiotaClient.V3.CRM.Contacts.Models;
using DamianH.HubSpot.KiotaClient.V3.CRM.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DamianH.HubSpot.Aspire;

public class HubSpotAspireHostingTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public void AddHubSpotSimulator_ConfiguresImageEndpointHealthCheckAndCommands()
    {
        var builder = DistributedApplication.CreateBuilder(["--publisher", "manifest"]);

        var hubspot = builder.AddHubSpotSimulator("hubspot", port: 18080);

        var resource = hubspot.Resource;
        resource.Name.ShouldBe("hubspot");
        resource.PrimaryEndpoint.EndpointName.ShouldBe("http");

        var imageAnnotation = resource.Annotations.OfType<ContainerImageAnnotation>().Single();
        imageAnnotation.Registry.ShouldBe("ghcr.io");
        imageAnnotation.Image.ShouldBe("damianh/hubspot-simulator");
        imageAnnotation.Tag.ShouldBe("latest");

        var endpoint = resource.Annotations.OfType<EndpointAnnotation>().Single(e => e.Name == "http");
        endpoint.Port.ShouldBe(18080);
        endpoint.TargetPort.ShouldBe(8080);
        endpoint.UriScheme.ShouldBe("http");

        resource.Annotations.OfType<HealthCheckAnnotation>().ShouldNotBeEmpty();

        var commandNames = resource.Annotations
            .OfType<ResourceCommandAnnotation>()
            .Select(c => c.Name)
            .ToHashSet();

        commandNames.ShouldContain("reset-portal");
        commandNames.ShouldContain("reseed-saas-crm");
        commandNames.ShouldContain("freeze-clock");
        commandNames.ShouldContain("resume-clock");
        commandNames.ShouldContain("advance-clock-1h");

        resource.ConnectionStringExpression.ValueExpression.ShouldContain("Endpoint=");
    }

    [Fact]
    public async Task AddHubSpotSimulator_FluentExtensions_ConfigureEnvironmentAndBindMounts()
    {
        var builder = DistributedApplication.CreateBuilder(["--publisher", "manifest"]);

        var hubspot = builder.AddHubSpotSimulator("hubspot")
            .WithSeed("empty")
            .WithPortalId(998877)
            .WithStrictValidation(false)
            .WithRateLimiting(true)
            .WithSnapshotFile("/tmp/portal-snapshot.json")
            .WithExtensionsDirectory("/tmp/my-extensions");

        var envVars = new Dictionary<string, object>();
        var context = new EnvironmentCallbackContext(builder.ExecutionContext, envVars);
        foreach (var annotation in hubspot.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        envVars["HUBSPOT_SIM_SEED"].ShouldBe("empty");
        envVars["HUBSPOT_SIM_PORTAL_ID"].ShouldBe("998877");
        envVars["HUBSPOT_SIM_STRICT_VALIDATION"].ShouldBe("false");
        envVars["HUBSPOT_SIM_RATE_LIMIT"].ShouldBe("true");
        envVars["HUBSPOT_SIM_SNAPSHOT"].ShouldBe("/data/snapshot.json");
        envVars["HUBSPOT_SIM_EXTENSIONS"].ShouldBe("/data/extensions");

        var mounts = hubspot.Resource.Annotations.OfType<ContainerMountAnnotation>().ToList();
        mounts.ShouldContain(m =>
            m.Source == "/tmp/portal-snapshot.json" &&
            m.Target == "/data/snapshot.json" &&
            m.IsReadOnly);
        mounts.ShouldContain(m =>
            m.Source == "/tmp/my-extensions" &&
            m.Target == "/data/extensions" &&
            m.IsReadOnly);
    }

    [Fact]
    public void AddHubSpotInProcessSimulator_ConfiguresNonProxiedEndpointHealthCheckAndCommands()
    {
        var builder = DistributedApplication.CreateBuilder(["--publisher", "manifest"]);

        var hubspot = builder.AddHubSpotInProcessSimulator("hubspot-inproc")
            .WithSeed("saas-crm")
            .WithPortalId(554433)
            .WithStrictValidation(false)
            .WithRateLimiting(false);

        var resource = hubspot.Resource;
        resource.Name.ShouldBe("hubspot-inproc");
        resource.PrimaryEndpoint.EndpointName.ShouldBe("http");

        var endpoint = resource.Annotations.OfType<EndpointAnnotation>().Single(e => e.Name == "http");
        endpoint.IsProxied.ShouldBeFalse();
        endpoint.UriScheme.ShouldBe("http");

        resource.Annotations.OfType<HealthCheckAnnotation>().ShouldNotBeEmpty();

        var commandNames = resource.Annotations
            .OfType<ResourceCommandAnnotation>()
            .Select(c => c.Name)
            .ToHashSet();

        commandNames.ShouldContain("reset-portal");
        commandNames.ShouldContain("reseed-saas-crm");
        commandNames.ShouldContain("freeze-clock");
        commandNames.ShouldContain("resume-clock");
        commandNames.ShouldContain("advance-clock-1h");
    }

    [Fact]
    public async Task AddHubSpotInProcessSimulator_RunsEndToEndWithKiotaDiClient()
    {
        var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            Args = [],
            DisableDashboard = true
        });

        var hubspot = builder.AddHubSpotInProcessSimulator("hubspot")
            .WithSeed("saas-crm")
            .WithPortalId(777888);

        var readyFired = false;
        builder.Eventing.Subscribe<ResourceReadyEvent>(hubspot.Resource, (_, _) =>
        {
            readyFired = true;
            return Task.CompletedTask;
        });

        await using var app = builder.Build();
        var eventing = app.Services.GetRequiredService<IDistributedApplicationEventing>();
        var loggerService = app.Services.GetRequiredService<ResourceLoggerService>();
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();

        try
        {
            // Publish Aspire's InitializeResourceEvent directly (avoids needing DCP binaries in unit tests).
            await eventing.PublishAsync(
                new InitializeResourceEvent(hubspot.Resource, eventing, loggerService, notifications, app.Services),
                _ct);

            readyFired.ShouldBeTrue();
            hubspot.Resource.BoundUri.ShouldNotBeNull();

            var connectionString = await hubspot.Resource.ConnectionStringExpression.GetValueAsync(_ct);
            connectionString.ShouldNotBeNullOrWhiteSpace();
            connectionString.ShouldStartWith("Endpoint=http://localhost:");

            // Verify simulator health and configured portal metadata directly
            using var http = new HttpClient { BaseAddress = hubspot.Resource.BoundUri };
            var healthResp = await http.GetAsync("/_sim/health", _ct);
            healthResp.StatusCode.ShouldBe(HttpStatusCode.OK);

            var metaResp = await http.GetFromJsonAsync<JsonElement>("/_sim/ui/metadata", _ct);
            metaResp.GetProperty("portalId").GetInt64().ShouldBe(777888);

            // Wire consuming app DI using the exact Aspire connection string
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:hubspot"] = connectionString
                })
                .Build();

            var services = new ServiceCollection();
            services.AddHubSpotClient(config, connectionName: "hubspot");
            services.AddHubSpotApiClient<HubSpotCRMContactsClient>();

            await using var sp = services.BuildServiceProvider();
            var contactsClient = sp.GetRequiredService<HubSpotCRMContactsClient>();

            var created = await contactsClient.Crm.V3.Objects.Contacts.PostAsync(
                new SimplePublicObjectInputForCreate
                {
                    Properties = new SimplePublicObjectInputForCreate_properties
                    {
                        AdditionalData = new Dictionary<string, object>
                        {
                            ["email"] = "aspire.user@example.com",
                            ["firstname"] = "Aspire",
                            ["lastname"] = "User"
                        }
                    }
                },
                cancellationToken: _ct);

            created.ShouldNotBeNull();
            created.Id.ShouldNotBeNullOrEmpty();

            var fetched = await contactsClient.Crm.V3.Objects.Contacts[created.Id].GetAsync(cancellationToken: _ct);
            fetched.ShouldNotBeNull();
            fetched.Properties!.AdditionalData.ShouldContainKeyAndValue("email", "aspire.user@example.com");
        }
        finally
        {
            await hubspot.Resource.StopServerAsync();
        }
    }
}
