using System.Net;
using DamianH.HubSpot.MockServer;
using DamianH.HubSpot.MockServer.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.ApplicationModel;

/// <summary>
/// An in-process, zero-Docker HubSpot Simulator resource hosted directly inside the Aspire AppHost.
/// </summary>
public partial class HubSpotInProcessSimulatorResource(string name) : Resource(name), IHubSpotSimulatorResource
{
    private readonly List<Action<HubSpotSimulatorOptions>> _configurators = [];
    private EndpointReference? _primaryEndpoint;
    private WebApplication? _app;

    /// <inheritdoc />
    public EndpointReference PrimaryEndpoint =>
        _primaryEndpoint ??= new EndpointReference(this, HubSpotSimulatorResource.PrimaryEndpointName);

    /// <summary>
    /// Gets the connection string expression (<c>Endpoint=http://...</c>) for the in-process HubSpot Simulator.
    /// </summary>
    public ReferenceExpression ConnectionStringExpression =>
        ReferenceExpression.Create($"Endpoint={PrimaryEndpoint.Property(EndpointProperty.Url)}");

    /// <summary>
    /// Gets the live base URI once the in-process simulator has started.
    /// </summary>
    public Uri? BoundUri { get; private set; }

    internal int? RequestedPort { get; set; }

    internal void AddConfiguration(Action<HubSpotSimulatorOptions> configure) =>
        _configurators.Add(configure);

    internal async Task<Uri> StartServerAsync(ILogger logger, CancellationToken cancellationToken)
    {
        if (_app is not null && BoundUri is not null)
        {
            return BoundUri;
        }

        var builder = WebApplication.CreateBuilder([]);
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, RequestedPort ?? 0);
        });

        builder.Services
            .Configure<ConsoleLifetimeOptions>(o => o.SuppressStatusMessages = true)
            .AddHubSpotSimulator(options =>
            {
                options.SeedPreset = "saas-crm";
                foreach (var configure in _configurators)
                {
                    configure(options);
                }
            });

        var app = builder.Build();
        app.MapHubSpotSimulator();

        await app.StartAsync(cancellationToken);

        _app = app;
        BoundUri = new Uri(app.Urls.First());
        LogSimulatorListening(logger, Name, BoundUri);
        return BoundUri;
    }

    internal async Task StopServerAsync()
    {
        var app = Interlocked.Exchange(ref _app, null);
        if (app is null)
        {
            return;
        }

        try
        {
            await app.StopAsync();
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "HubSpot in-process simulator '{Name}' listening on {Uri}.")]
    private static partial void LogSimulatorListening(ILogger logger, string name, Uri uri);
}
