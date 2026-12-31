# DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection

Host-agnostic .NET dependency injection extensions for the `DamianH.HubSpot.KiotaClient.*` client packages. Works identically in production (against `https://api.hubapi.com`), local development, and .NET Aspire (against `DamianH.HubSpot.Simulator.Aspire.Hosting`) with zero Aspire runtime dependency.

## Install

```bash
dotnet add package DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection
```

## Quick Start

```csharp
using DamianH.HubSpot.KiotaClient.V3.CRM;

// Reads HubSpot section (HubSpot:BaseUrl, HubSpot:AccessToken)
// and ConnectionStrings:hubspot (automatically injected by Aspire's .WithReference(hubspot))
builder.Services.AddHubSpotClient(builder.Configuration);

// Register specific generated Kiota API clients directly:
builder.Services.AddHubSpotCRMContactsClientV3();
builder.Services.AddHubSpotCRMDealsClientV3();

// Optional health check:
builder.Services.AddHealthChecks().AddHubSpotHealthCheck();
```

The versioned registration methods come from the client packages. They construct clients directly from `IRequestAdapter`, without reflection. Use these methods for Native AOT rather than `AddHubSpotApiClient<TClient>()` or `IHubSpotClientFactory.Create<TClient>()`. This does not imply AOT compatibility for every Kiota feature, such as arbitrary objects in `AdditionalData`.

In applications that do not use Native AOT, you can also inject `IHubSpotClientFactory` to instantiate clients on demand:

```csharp
public class SyncService(IHubSpotClientFactory hubSpot)
{
    public async Task RunAsync(CancellationToken ct)
    {
        var contacts = hubSpot.Create<HubSpotCRMContactsClient>();
        var page = await contacts.Crm.V3.Objects.Contacts.GetAsync(cancellationToken: ct);
    }
}
```

## Connection String Formats

`ConnectionStrings:{name}` supports both:
- Key/value pairs: `Endpoint=http://localhost:5000;AccessToken=pat-na1-...`
- Bare URI: `http://localhost:5000` (anonymous, ideal for local HubSpot Simulator)

## Multi-Portal Support (Keyed DI)

```csharp
builder.Services.AddKeyedHubSpotClient("eu-portal", builder.Configuration);
builder.Services.AddKeyedHubSpotCRMContactsClientV3("eu-portal");
```
