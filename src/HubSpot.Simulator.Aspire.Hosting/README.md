# DamianH.HubSpot.Simulator.Aspire.Hosting

.NET Aspire hosting integration for the purely in-memory **HubSpot Simulator**.

## Install

```bash
dotnet add package DamianH.HubSpot.Simulator.Aspire.Hosting
```

## Container Mode (Includes Full Blazor WebAssembly Simulator UI)

Runs the published `ghcr.io/damianh/hubspot-simulator` container image with health checks (`/_sim/health`), Dashboard URLs, and Dashboard commands:

```csharp
var builder = DistributedApplication.CreateBuilder(args);

var hubspot = builder.AddHubSpotSimulator("hubspot")
    .WithSeed("saas-crm")
    .WithPortalId(12345678)
    .WithRateLimiting(false);

builder.AddProject<Projects.MyApi>("api")
    .WithReference(hubspot)
    .WaitFor(hubspot);

builder.Build().Run();
```

## In-Process Mode (Zero Docker Required)

Hosts the in-memory HubSpot Simulator directly inside the Aspire AppHost via Kestrel — instant startup and zero container runtime dependency:

```csharp
var hubspot = builder.AddHubSpotInProcessSimulator("hubspot")
    .WithSeed("saas-crm")
    .WithPortalId(12345678);

builder.AddProject<Projects.MyApi>("api")
    .WithReference(hubspot)
    .WaitFor(hubspot);
```

## Fluent Configuration

| Method | Description |
|---|---|
| `.WithSeed("saas-crm" \| "empty")` | Initial seed dataset (`HUBSPOT_SIM_SEED`) |
| `.WithPortalId(long)` | Simulated HubSpot portal ID (`HUBSPOT_SIM_PORTAL_ID`) |
| `.WithStrictValidation(bool)` | Toggle strict schema/property validation (`HUBSPOT_SIM_STRICT_VALIDATION`) |
| `.WithRateLimiting(bool)` | Enable token-bucket `429` rate limiting (`HUBSPOT_SIM_RATE_LIMIT`) |
| `.WithSnapshotFile(path)` | Load a JSON portal snapshot on startup (bind-mounted in container mode) |
| `.WithExtensionsDirectory(path)` | Mount local HubSpot UI Extension `*-hsmeta.json` manifests |

## Aspire Dashboard Commands

Both container and in-process resources register interactive Dashboard commands backed by the simulator control plane (`/_sim/*`):
- **Reset Portal** (`POST /_sim/reset`)
- **Reseed SaaS CRM** (`POST /_sim/reset?seed=saas-crm`)
- **Freeze Clock** (`POST /_sim/clock/freeze`)
- **Resume Clock** (`POST /_sim/clock/resume`)
- **Advance Clock +1h** (`POST /_sim/clock/advance`)

## Wiring Consuming Services

Pair with [`DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection`](https://www.nuget.org/packages/DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection/) in your API/worker services:

```csharp
builder.Services.AddHubSpotClient(builder.Configuration, connectionName: "hubspot");
builder.Services.AddHubSpotApiClient<HubSpotCRMContactsV3Client>();
```
