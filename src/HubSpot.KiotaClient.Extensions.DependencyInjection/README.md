# DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection

Host-agnostic .NET dependency injection extensions for the `DamianH.HubSpot.KiotaClient.*` client packages. Works identically in production (against `https://api.hubapi.com`), local development, and .NET Aspire (against `DamianH.HubSpot.Simulator.Aspire.Hosting`) with zero Aspire runtime dependency.

## Install

```bash
dotnet add package DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection
```

## Quick Start

```csharp
// Reads HubSpot section (HubSpot:BaseUrl, HubSpot:AccessToken)
// and ConnectionStrings:hubspot (automatically injected by Aspire's .WithReference(hubspot))
builder.Services.AddHubSpotClient(builder.Configuration);

// Register specific generated Kiota API clients directly:
builder.Services.AddHubSpotApiClient<HubSpotCRMContactsClient>();
builder.Services.AddHubSpotApiClient<HubSpotCRMDealsClient>();

// Optional health check:
builder.Services.AddHealthChecks().AddHubSpotHealthCheck();
```

Or inject `IHubSpotClientFactory` to instantiate any generated Kiota client on demand:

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
builder.Services.AddKeyedHubSpotApiClient<HubSpotCRMContactsClient>("eu-portal");
```
