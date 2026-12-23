using DamianH.HubSpot.MockServer.Commands;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Engines;
using DamianH.HubSpot.MockServer.Events;
using DamianH.HubSpot.MockServer.Extensions;
using DamianH.HubSpot.MockServer.Policies;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Seeds;
using DamianH.HubSpot.MockServer.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DamianH.HubSpot.MockServer;

public class HubSpotMockServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private HubSpotMockServer(WebApplication app, Uri uri)
    {
        _app = app;
        Uri = uri;
    }

    public Uri Uri { get; private set; }

    public Uri BaseUri => Uri;

    public IServiceProvider Services => _app.Services;

    public PortalState Portal => _app.Services.GetRequiredService<PortalState>();

    public SimulatorClock Clock => _app.Services.GetRequiredService<SimulatorClock>();

    public ObjectTypeRegistry Registry => _app.Services.GetRequiredService<ObjectTypeRegistry>();

    public CrmRecordStore Records => _app.Services.GetRequiredService<CrmRecordStore>();

    public AssociationGraph Associations => _app.Services.GetRequiredService<AssociationGraph>();

    public CommandBus Commands => _app.Services.GetRequiredService<CommandBus>();

    public DomainEventBus Events => _app.Services.GetRequiredService<DomainEventBus>();

    public SimulatorOutbox Outbox => _app.Services.GetRequiredService<SimulatorOutbox>();

    public CalculatedPropertyEngine CalculatedProperties => _app.Services.GetRequiredService<CalculatedPropertyEngine>();

    public WorkflowEngine Workflows => _app.Services.GetRequiredService<WorkflowEngine>();

    public SeedCatalog Seeds => _app.Services.GetRequiredService<SeedCatalog>();

    public TokenBucketRateLimiter RateLimiter => _app.Services.GetRequiredService<TokenBucketRateLimiter>();

    public FaultInjectionStore Faults => _app.Services.GetRequiredService<FaultInjectionStore>();

    public UiExtensionRegistry Extensions => _app.Services.GetRequiredService<UiExtensionRegistry>();

    public static Task<HubSpotMockServer> StartNew() => StartNew(null);

    public static async Task<HubSpotMockServer> StartNew(Action<HubSpotSimulatorOptions>? configure)
    {
        var builder = WebApplication.CreateBuilder([]);

        builder.WebHost.ConfigureKestrel(options => { options.Listen(System.Net.IPAddress.Loopback, 0); });

        builder.Services
            .Configure<ConsoleLifetimeOptions>(options => options.SuppressStatusMessages = true)
            .AddHubSpotSimulator(configure);

        var app = builder.Build();
        app.MapHubSpotSimulator();

        await app.StartAsync();

        var addresses = app.Urls;
        var uri = new Uri(addresses.First());

        return new HubSpotMockServer(app, uri);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
