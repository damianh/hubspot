using System.Globalization;
using System.Net.Http.Json;
using Aspire.Hosting.ApplicationModel;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.Simulator.Aspire.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting;

/// <summary>
/// Extension methods for adding and configuring HubSpot Simulator resources in a .NET Aspire AppHost.
/// </summary>
public static class HubSpotSimulatorResourceBuilderExtensions
{
    private const string ContainerSnapshotPath = "/data/snapshot.json";
    private const string ContainerExtensionsPath = "/data/extensions";

    /// <summary>
    /// Adds a container-backed HubSpot Simulator resource (including the Blazor WebAssembly UI)
    /// using the <c>ghcr.io/damianh/hubspot-simulator</c> image.
    /// </summary>
    /// <param name="builder">The distributed application builder.</param>
    /// <param name="name">The resource name.</param>
    /// <param name="port">Optional fixed host port. When omitted, Aspire allocates an ephemeral port.</param>
    /// <returns>A resource builder for further configuration.</returns>
    public static IResourceBuilder<HubSpotSimulatorResource> AddHubSpotSimulator(
        this IDistributedApplicationBuilder builder,
        [ResourceName] string name,
        int? port = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var resource = new HubSpotSimulatorResource(name);

        return builder.AddResource(resource)
            .WithImage(HubSpotSimulatorContainerImageTags.Image, HubSpotSimulatorContainerImageTags.Tag)
            .WithImageRegistry(HubSpotSimulatorContainerImageTags.Registry)
            .WithHttpEndpoint(
                port: port,
                targetPort: HubSpotSimulatorResource.ContainerPort,
                name: HubSpotSimulatorResource.PrimaryEndpointName)
            .WithUrlForEndpoint(HubSpotSimulatorResource.PrimaryEndpointName, url =>
            {
                url.DisplayText = "HubSpot Simulator UI";
            })
            .WithHttpHealthCheck("/_sim/health", endpointName: HubSpotSimulatorResource.PrimaryEndpointName)
            .WithSimulatorCommands();
    }

    /// <summary>
    /// Adds an in-process HubSpot Simulator resource that runs directly inside the AppHost
    /// with zero Docker/container requirement.
    /// </summary>
    /// <param name="builder">The distributed application builder.</param>
    /// <param name="name">The resource name.</param>
    /// <param name="port">Optional fixed loopback port. When omitted, an ephemeral port is allocated.</param>
    /// <param name="configure">Optional callback to customize <see cref="HubSpotSimulatorOptions"/>.</param>
    /// <returns>A resource builder for further configuration.</returns>
    public static IResourceBuilder<HubSpotInProcessSimulatorResource> AddHubSpotInProcessSimulator(
        this IDistributedApplicationBuilder builder,
        [ResourceName] string name,
        int? port = null,
        Action<HubSpotSimulatorOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var resource = new HubSpotInProcessSimulatorResource(name)
        {
            RequestedPort = port
        };

        if (configure is not null)
        {
            resource.AddConfiguration(configure);
        }

        var endpointAnnotation = new EndpointAnnotation(
            System.Net.Sockets.ProtocolType.Tcp,
            uriScheme: "http",
            transport: "http",
            name: HubSpotSimulatorResource.PrimaryEndpointName,
            port: port,
            isProxied: false);

        var resourceBuilder = builder.AddResource(resource)
            .WithAnnotation(endpointAnnotation)
            .WithUrlForEndpoint(HubSpotSimulatorResource.PrimaryEndpointName, url =>
            {
                url.DisplayText = "HubSpot Simulator API";
            })
            .WithHttpHealthCheck("/_sim/health", endpointName: HubSpotSimulatorResource.PrimaryEndpointName)
            .WithSimulatorCommands();

        builder.Services.AddSingleton<IHostedService>(new HubSpotInProcessSimulatorCleanupService(resource));

        // Start Kestrel during BeforeStart so AllocatedEndpoint is populated before
        // dependent resources evaluate WithReference / ConnectionStringExpression.
        builder.Eventing.Subscribe<BeforeStartEvent>(async (evt, ct) =>
        {
            if (builder.ExecutionContext.IsPublishMode)
            {
                return;
            }

            var loggerService = evt.Services.GetRequiredService<ResourceLoggerService>();
            var logger = loggerService.GetLogger(resource);
            var uri = await resource.StartServerAsync(logger, ct);

            endpointAnnotation.AllocatedEndpoint = new AllocatedEndpoint(
                endpointAnnotation,
                "localhost",
                uri.Port);
        });

        resourceBuilder.OnInitializeResource(async (res, evt, ct) =>
        {
            var uri = res.BoundUri ?? await res.StartServerAsync(evt.Logger, ct);

            endpointAnnotation.AllocatedEndpoint ??= new AllocatedEndpoint(
                endpointAnnotation,
                "localhost",
                uri.Port);

            await evt.Notifications.PublishUpdateAsync(res, snapshot => snapshot with
            {
                ResourceType = "HubSpotSimulator",
                State = new ResourceStateSnapshot(KnownResourceStates.Running, KnownResourceStateStyles.Success),
                StartTimeStamp = DateTime.UtcNow,
                Urls =
                [
                    new UrlSnapshot(
                        HubSpotSimulatorResource.PrimaryEndpointName,
                        uri.ToString(),
                        false)
                    {
                        DisplayProperties = new UrlDisplayPropertiesSnapshot("HubSpot Simulator API")
                    }
                ],
                Properties = snapshot.Properties.Add(
                    new ResourcePropertySnapshot("simulator.mode", "in-process"))
            });

            await evt.Eventing.PublishAsync(new ResourceReadyEvent(res, evt.Services), ct);
        });

        return resourceBuilder;
    }

    /// <summary>
    /// Configures the initial seed pack (for example, <c>saas-crm</c> or <c>empty</c>).
    /// </summary>
    public static IResourceBuilder<T> WithSeed<T>(this IResourceBuilder<T> builder, string seedPreset)
        where T : IHubSpotSimulatorResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(seedPreset);

        if (builder.Resource is HubSpotInProcessSimulatorResource inProcess)
        {
            inProcess.AddConfiguration(o => o.SeedPreset = seedPreset);
            return builder;
        }

        if (builder is IResourceBuilder<HubSpotSimulatorResource> containerBuilder)
        {
            containerBuilder.WithEnvironment("HUBSPOT_SIM_SEED", seedPreset);
        }

        return builder;
    }

    /// <summary>
    /// Configures the simulated HubSpot portal ID.
    /// </summary>
    public static IResourceBuilder<T> WithPortalId<T>(this IResourceBuilder<T> builder, long portalId)
        where T : IHubSpotSimulatorResource
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (builder.Resource is HubSpotInProcessSimulatorResource inProcess)
        {
            inProcess.AddConfiguration(o => o.PortalId = portalId);
            return builder;
        }

        if (builder is IResourceBuilder<HubSpotSimulatorResource> containerBuilder)
        {
            containerBuilder.WithEnvironment("HUBSPOT_SIM_PORTAL_ID", portalId.ToString(CultureInfo.InvariantCulture));
        }

        return builder;
    }

    /// <summary>
    /// Enables or disables strict HubSpot schema and property validation.
    /// </summary>
    public static IResourceBuilder<T> WithStrictValidation<T>(this IResourceBuilder<T> builder, bool enabled = true)
        where T : IHubSpotSimulatorResource
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (builder.Resource is HubSpotInProcessSimulatorResource inProcess)
        {
            inProcess.AddConfiguration(o => o.StrictValidation = enabled);
            return builder;
        }

        if (builder is IResourceBuilder<HubSpotSimulatorResource> containerBuilder)
        {
            containerBuilder.WithEnvironment("HUBSPOT_SIM_STRICT_VALIDATION", enabled ? "true" : "false");
        }

        return builder;
    }

    /// <summary>
    /// Enables or disables HubSpot token-bucket rate-limit simulation (<c>429</c> / <c>X-HubSpot-RateLimit-*</c>).
    /// </summary>
    public static IResourceBuilder<T> WithRateLimiting<T>(this IResourceBuilder<T> builder, bool enabled = true)
        where T : IHubSpotSimulatorResource
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (builder.Resource is HubSpotInProcessSimulatorResource inProcess)
        {
            inProcess.AddConfiguration(o => o.EnableRateLimiting = enabled);
            return builder;
        }

        if (builder is IResourceBuilder<HubSpotSimulatorResource> containerBuilder)
        {
            containerBuilder.WithEnvironment("HUBSPOT_SIM_RATE_LIMIT", enabled ? "true" : "false");
        }

        return builder;
    }

    /// <summary>
    /// Loads a portal snapshot JSON file on simulator startup.
    /// For container resources, bind-mounts the file read-only into the container.
    /// </summary>
    public static IResourceBuilder<T> WithSnapshotFile<T>(this IResourceBuilder<T> builder, string hostPath)
        where T : IHubSpotSimulatorResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostPath);

        if (builder.Resource is HubSpotInProcessSimulatorResource inProcess)
        {
            inProcess.AddConfiguration(o => o.SeedFilePath = hostPath);
            return builder;
        }

        if (builder is IResourceBuilder<HubSpotSimulatorResource> containerBuilder)
        {
            containerBuilder
                .WithBindMount(hostPath, ContainerSnapshotPath, isReadOnly: true)
                .WithEnvironment("HUBSPOT_SIM_SNAPSHOT", ContainerSnapshotPath);
        }

        return builder;
    }

    /// <summary>
    /// Mounts a local directory of HubSpot UI Extension manifests (<c>*-hsmeta.json</c>).
    /// For container resources, bind-mounts the directory read-only into the container.
    /// </summary>
    public static IResourceBuilder<T> WithExtensionsDirectory<T>(this IResourceBuilder<T> builder, string hostPath)
        where T : IHubSpotSimulatorResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostPath);

        if (builder.Resource is HubSpotInProcessSimulatorResource inProcess)
        {
            inProcess.AddConfiguration(o => o.ExtensionsDirectory = hostPath);
            return builder;
        }

        if (builder is IResourceBuilder<HubSpotSimulatorResource> containerBuilder)
        {
            containerBuilder
                .WithBindMount(hostPath, ContainerExtensionsPath, isReadOnly: true)
                .WithEnvironment("HUBSPOT_SIM_EXTENSIONS", ContainerExtensionsPath);
        }

        return builder;
    }

    private static IResourceBuilder<T> WithSimulatorCommands<T>(this IResourceBuilder<T> builder)
        where T : IHubSpotSimulatorResource =>
        builder
            .WithHttpCommand(
                path: "/_sim/reset",
                displayName: "Reset Portal",
                endpointName: HubSpotSimulatorResource.PrimaryEndpointName,
                commandName: "reset-portal",
                commandOptions: new HttpCommandOptions
                {
                    Method = HttpMethod.Post,
                    Description = "Clears all records, associations, and state in the simulated portal.",
                    ConfirmationMessage = "Reset all HubSpot Simulator portal data?",
                    IconName = "ArrowReset"
                })
            .WithHttpCommand(
                path: "/_sim/reset?seed=saas-crm",
                displayName: "Reseed SaaS CRM",
                endpointName: HubSpotSimulatorResource.PrimaryEndpointName,
                commandName: "reseed-saas-crm",
                commandOptions: new HttpCommandOptions
                {
                    Method = HttpMethod.Post,
                    Description = "Resets the portal and loads the default SaaS CRM seed dataset.",
                    IconName = "DatabaseArrowUp"
                })
            .WithHttpCommand(
                path: "/_sim/clock/freeze",
                displayName: "Freeze Clock",
                endpointName: HubSpotSimulatorResource.PrimaryEndpointName,
                commandName: "freeze-clock",
                commandOptions: new HttpCommandOptions
                {
                    Method = HttpMethod.Post,
                    Description = "Freezes the simulator's virtual clock at its current UTC time.",
                    IconName = "Pause"
                })
            .WithHttpCommand(
                path: "/_sim/clock/resume",
                displayName: "Resume Clock",
                endpointName: HubSpotSimulatorResource.PrimaryEndpointName,
                commandName: "resume-clock",
                commandOptions: new HttpCommandOptions
                {
                    Method = HttpMethod.Post,
                    Description = "Resumes the simulator's virtual clock.",
                    IconName = "Play"
                })
            .WithHttpCommand(
                path: "/_sim/clock/advance",
                displayName: "Advance Clock +1h",
                endpointName: HubSpotSimulatorResource.PrimaryEndpointName,
                commandName: "advance-clock-1h",
                commandOptions: new HttpCommandOptions
                {
                    Method = HttpMethod.Post,
                    Description = "Advances the simulator's virtual clock forward by 1 hour.",
                    IconName = "FastForward",
                    PrepareRequest = context =>
                    {
                        context.Request.Content = JsonContent.Create(new { hours = 1 });
                        return Task.CompletedTask;
                    }
                });

    private sealed class HubSpotInProcessSimulatorCleanupService(HubSpotInProcessSimulatorResource resource) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => resource.StopServerAsync();
    }
}
