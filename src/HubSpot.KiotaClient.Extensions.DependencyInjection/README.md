# DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection

Host-agnostic .NET dependency injection extensions for [`DamianH.HubSpot.KiotaClient`](https://www.nuget.org/packages/DamianH.HubSpot.KiotaClient/). Works identically in production (against `https://api.hubapi.com`), local development, and .NET Aspire (against `DamianH.HubSpot.Simulator.Aspire.Hosting`) with zero Aspire runtime dependency.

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
builder.Services.AddHubSpotApiClient<HubSpotCRMContactsV3Client>();
builder.Services.AddHubSpotApiClient<HubSpotCRMDealsV3Client>();

// Optional health check:
builder.Services.AddHealthChecks().AddHubSpotHealthCheck();
```

Or inject `IHubSpotClientFactory` to instantiate any generated Kiota client on demand:

```csharp
public class SyncService(IHubSpotClientFactory hubSpot)
{
    public async Task RunAsync(CancellationToken ct)
    {
        var contacts = hubSpot.Create<HubSpotCRMContactsV3Client>();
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
builder.Services.AddKeyedHubSpotApiClient<HubSpotCRMContactsV3Client>("eu-portal");
```
