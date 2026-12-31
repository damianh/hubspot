# HubSpot .NET Client & Mock Server

[![CI](https://github.com/damianh/hubspot/actions/workflows/ci.yml/badge.svg)](https://github.com/damianh/hubspot/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/damianh/hubspot)
[![.NET](https://img.shields.io/badge/.NET-10.0-purple.svg)](https://dotnet.microsoft.com/)
[![GitHub Stars](https://img.shields.io/github/stars/damianh/hubspot.svg)](https://github.com/damianh/hubspot/stargazers)

A comprehensive .NET library for interacting with HubSpot APIs.

## Packages

| Package | Description | NuGet | Downloads |
|---------|-------------|-------|-----------|
| **DamianH.HubSpot.KiotaClient.{Version}.{Domain}** | Auto-generated HubSpot API clients using Microsoft Kiota, one package per API version and domain (e.g. `DamianH.HubSpot.KiotaClient.V3.CRM`), plus `DamianH.HubSpot.KiotaClient.{Version}` meta-packages. See [src/Clients/README.md](src/Clients/README.md). | [Search](https://www.nuget.org/packages?q=DamianH.HubSpot.KiotaClient) | |
| **DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection** | Host-agnostic .NET DI, configuration, keyed multi-portal, and health check extensions for Kiota clients | [![NuGet](https://img.shields.io/nuget/v/DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection.svg)](https://www.nuget.org/packages/DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection/) | [![Downloads](https://img.shields.io/nuget/dt/DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection.svg)](https://www.nuget.org/packages/DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection/) |
| **DamianH.HubSpot.MockServer** | In-memory HubSpot simulator & mock server for testing without external dependencies | [![NuGet](https://img.shields.io/nuget/v/DamianH.HubSpot.MockServer.svg)](https://www.nuget.org/packages/DamianH.HubSpot.MockServer/) | [![Downloads](https://img.shields.io/nuget/dt/DamianH.HubSpot.MockServer.svg)](https://www.nuget.org/packages/DamianH.HubSpot.MockServer/) |
| **DamianH.HubSpot.Simulator.Aspire.Hosting** | .NET Aspire AppHost integration for the HubSpot Simulator (container and zero-Docker in-process modes) | [![NuGet](https://img.shields.io/nuget/v/DamianH.HubSpot.Simulator.Aspire.Hosting.svg)](https://www.nuget.org/packages/DamianH.HubSpot.Simulator.Aspire.Hosting/) | [![Downloads](https://img.shields.io/nuget/dt/DamianH.HubSpot.Simulator.Aspire.Hosting.svg)](https://www.nuget.org/packages/DamianH.HubSpot.Simulator.Aspire.Hosting/) |
| **DamianH.HubSpot.Cli** | CLI tool for interacting with the HubSpot API | [![NuGet](https://img.shields.io/nuget/v/DamianH.HubSpot.Cli.svg)](https://www.nuget.org/packages/DamianH.HubSpot.Cli/) | [![Downloads](https://img.shields.io/nuget/dt/DamianH.HubSpot.Cli.svg)](https://www.nuget.org/packages/DamianH.HubSpot.Cli/) |

Container image: `ghcr.io/damianh/hubspot-simulator` (multi-arch `linux/amd64` + `linux/arm64`).

## Versioning

All packages and the `ghcr.io/damianh/hubspot-simulator` container image use
calendar versioning: **YY.Mdd.N**, for example `26.1225.1` (Dec 25, 2026) or
`26.105.1` (Jan 5, 2026). The year, unpadded month, and zero-padded day come
from the UTC release date. Stable daily build numbers (`N`) start at 1 and
increment within each UTC day, resetting to 1 on the next day.

Run the `release` workflow to publish a stable release. It automatically chooses
the next build number from existing `vYY.Mdd.N` tags and uses the same version
for all NuGet packages, the GHCR container image, and the GitHub release. The
workflow always publishes to GitHub Packages and GHCR; enable `push_to_nuget`
to publish to NuGet.org as well. Existing tags are never replaced, and
historical releases remain intact. Release runs are serialized; a conflicting
tag creation fails rather than overwriting a release.

Local builds default to `YY.Mdd.0-dev`. CI packages use
`YY.Mdd.0-ci.RUN_ID.RUN_ATTEMPT` and are uploaded as artifacts, not published.
Revision 0 is reserved for these prerelease builds. To build and pack with a
specific version, pass the same `-p:Version=26.1225.1` to both commands.

Calendar versions indicate release timing, **not backwards compatibility**.
Review release notes before upgrading, particularly when generated HubSpot APIs
have changed or been removed.

## CI tests

Release builds treat compiler warnings as errors in every project.

CI runs on pull requests, pushes to `main`, and manual dispatch. For a branch
without a pull request, use **Run workflow** to validate it on demand.
The `test-reports` artifact contains xUnit XML reports with per-test durations.
Tests in different xUnit classes run in parallel by default; mock server
integration tests use a fresh server and in-memory state for each test.

## Quick Start

### Using the HubSpot Client

```csharp
using DamianH.HubSpot;

// Create a client with your access token
var client = new HubSpotClient("your-access-token");

// Work with CRM objects
var companies = await client.Crm.V3.Objects.Companies.GetAsync();
var contacts = await client.Crm.V3.Objects.Contacts.GetAsync();

// Create a new contact
var newContact = await client.Crm.V3.Objects.Contacts.PostAsync(new SimplePublicObjectInputForCreate 
{
    Properties = new Dictionary<string, string>
    {
        ["email"] = "test@example.com",
        ["firstname"] = "John",
        ["lastname"] = "Doe"
    }
});
```

### Using the Mock Server in Tests

```csharp
using DamianH.HubSpot.MockServer;

public class MyTests : IAsyncLifetime
{
    private HubSpotMockServer _mockServer;
    private HubSpotClient _client;

    public async Task InitializeAsync()
    {
        _mockServer = await HubSpotMockServer.StartNew();
        _client = new HubSpotClient("mock-token", _mockServer.BaseUri);
    }

    [Fact]
    public async Task CanCreateAndRetrieveContact()
    {
        // Create contact through mock server
        var created = await _client.Crm.V3.Objects.Contacts.PostAsync(new() 
        {
            Properties = new Dictionary<string, string> 
            { 
                ["email"] = "test@example.com" 
            }
        });
        
        // Retrieve it back
        var retrieved = await _client.Crm.V3.Objects.Contacts[created.Id].GetAsync();
        
        Assert.Equal("test@example.com", retrieved.Properties["email"]);
    }

    public async Task DisposeAsync() => await _mockServer.DisposeAsync();
}
```

### Running the Standalone HubSpot Simulator (Web UI + Container)

`src/HubSpot.Simulator` hosts the full in-memory simulator alongside a **HubSpot Canvas Blazor WebAssembly UI** (zero Node/npm build step) and supports `.NET` SDK container publishing.

```bash
# Run locally with the default SaaS CRM seed pack (http://localhost:8080)
dotnet run --project src/HubSpot.Simulator -- --port 8080 --seed saas-crm

# Load a saved JSON portal snapshot, enable rate limiting, and mount local UI Extensions
dotnet run --project src/HubSpot.Simulator -- \
  --port 8080 \
  --snapshot ./fixtures/portal.json \
  --rate-limit true \
  --extensions ./path/to/my-hubspot-app/src/app
```

**Supported CLI flags & environment variables:**
- `--port` / `HUBSPOT_SIM_PORT` (default `8080`)
- `--seed` / `HUBSPOT_SIM_SEED` (`saas-crm`, `empty`)
- `--snapshot` / `HUBSPOT_SIM_SNAPSHOT` (path to JSON portal snapshot)
- `--strict-validation` / `HUBSPOT_SIM_STRICT_VALIDATION` (default `true`)
- `--rate-limit` / `HUBSPOT_SIM_RATE_LIMIT` (default `false`)
- `--extensions` / `HUBSPOT_SIM_EXTENSIONS` (directory containing `app-hsmeta.json` and `*-hsmeta.json`)
- `--portal-id` / `HUBSPOT_SIM_PORTAL_ID`

**Publish & run as a container (no Dockerfile required):**
```bash
dotnet publish src/HubSpot.Simulator --os linux --arch x64 -t:PublishContainer
docker run --rm -p 8080:8080 -e HUBSPOT_SIM_SEED=saas-crm ghcr.io/damianh/hubspot-simulator:latest
```

### Using the HubSpot Simulator with .NET Aspire

Install `DamianH.HubSpot.Simulator.Aspire.Hosting` in your AppHost and `DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection` in your API/worker services:

```csharp
// AppHost Program.cs
var builder = DistributedApplication.CreateBuilder(args);

// Container mode (full Blazor WebAssembly Simulator UI + APIs):
var hubspot = builder.AddHubSpotSimulator("hubspot")
    .WithSeed("saas-crm")
    .WithPortalId(12345678);

// Or zero-Docker in-process mode (embedded Kestrel in AppHost):
// var hubspot = builder.AddHubSpotInProcessSimulator("hubspot").WithSeed("saas-crm");

builder.AddProject<Projects.MyApi>("api")
    .WithReference(hubspot)
    .WaitFor(hubspot);

builder.Build().Run();
```

```csharp
// Consuming API / Worker Program.cs (works identically in production and Aspire)
using DamianH.HubSpot.KiotaClient.V3.CRM;

builder.Services.AddHubSpotClient(builder.Configuration, connectionName: "hubspot");
builder.Services.AddHubSpotCRMContactsClientV3();
builder.Services.AddHealthChecks().AddHubSpotHealthCheck();
```

**Simulator Control Plane (`/_sim/*`):**
- `GET/POST /_sim/snapshot`, `POST /_sim/reset?seed=...`, `GET /_sim/seeds`
- `GET /_sim/clock`, `POST /_sim/clock/freeze|advance|set|resume`
- `GET /_sim/events`, `GET /_sim/events/stream` (live SSE stream with `CorrelationId`/`CausationId`)
- `GET /_sim/webhooks/deliveries`, `POST /_sim/webhooks/deliveries/{id}/replay`, `GET /_sim/outbox/emails|timeline`
- `GET/POST/PUT/DELETE /_sim/workflows`
- `GET/PUT /_sim/policies/ratelimit`, `GET/POST/DELETE /_sim/policies/faults`
- `GET/POST/DELETE /_sim/extensions`, `POST /_sim/extensions/proxy` (faithful Web Worker `hubspot.fetch()` proxy with allowlists, header stripping, v3 HMAC signing, and legacy CRM card proxying)

## Building & Testing

### Prerequisites
- .NET 10.0 SDK or later
- PowerShell (for client generation)

### Build the Solution
```bash
dotnet build hubspot.sln
```

### Run Tests
```bash
dotnet test hubspot.sln
```

All tests should pass - the test suite validates both the mock server implementation and client functionality.

### Regenerate Kiota Clients

When HubSpot updates their APIs, regenerate the client:

```powershell
.\tool\generate.ps1
```

Alternatively, from the repository root, run `dotnet run --project tool/Generate`.
Both PowerShell entry points resolve paths relative to the repository, not the
caller's current directory.

Generation is incremental. Every run downloads HubSpot's catalog and specifications and compares them with the
committed snapshot in `specs/` (`specs/catalog.json`, one `specs/{Version}/{Domain}/{Area}.json` per client, and
`specs/fingerprint.txt`, a hash of the pinned Kiota version and the generator's sources). A domain package is copied
unchanged when its area set and every area's specification match the snapshot and the fingerprint is unchanged;
otherwise every area of that domain is regenerated, because shared models are de-duplicated across a domain's areas.
A successful run rewrites the snapshot, so spec changes appear as reviewable diffs.

| Option | Effect |
|---|---|
| `--offline` | Use the committed `specs/` snapshot instead of downloading (reproducible; useful after changing the generator). |
| `--force` | Regenerate every domain even if nothing changed. |

The `regenerate-clients` workflow runs this daily and opens (or updates) a pull request on the
`automation/regenerate-clients` branch when HubSpot changed anything. Pull requests created with the default
`GITHUB_TOKEN` don't trigger CI; set a `REGENERATE_TOKEN` secret (fine-grained PAT or GitHub App token with contents
and pull-request write access) so they do.

The generator reads every API/version from HubSpot's live
[OpenAPI catalog](https://api.hubspot.com/public/api/spec/v1/specs), including
beta/developer-preview versions and the Test group. It uses the Kiota version
pinned in `.config/dotnet-tools.json`, bypasses Kiota's spec cache, and
regenerates into staging. Only a
complete successful run replaces the generated subfolders of `src/Clients`; the
resulting clients exactly match that run's catalog, removing versions no longer
published. A failed run exits nonzero, preserves the existing clients, and
writes `src/Clients/generated-report-failed.txt`. Successful runs
write `src/Clients/generated-report.txt` and regenerate the client projects and `build/Clients.proj`.

An exact catalog refresh can remove public generated types. In particular,
HubSpot no longer lists the generic `CRM.Objects` V3, V202509, and V202603
clients; consumers should use the matching `CRM.CustomObjects` client for
generic object-type operations or an object-specific client. The
`CRM.ForecastTypes`, `CRM.Forecasts`, `DataStudio.DatasourceIngestion`, and
`Meta.Origins` V202609beta clients are also no longer listed; use their
currently published versions instead.

The current Contracts V3 specification exposes reads only. The mock server's
existing contract-write tests use the generic Custom Objects client while
continuing to verify reads with the Contracts client.

Important: Never manually edit files marked with `// <auto-generated/>` - they will be overwritten during regeneration.

## Supported APIs

The mock server implements comprehensive support for HubSpot APIs:

### CRM APIs
- **Standard Objects**: Companies, Contacts, Deals, Line Items, Products, Tickets, Quotes, Goals, Calls, Emails, Meetings, Notes, Tasks, Postal Mail, Communications
- **Custom Objects**: Full CRUD + search support
- **Associations**: Create, read, and manage associations between objects
- **Properties**: Custom property definitions and management
- **Pipelines**: Deal and ticket pipelines with stages
- **Owners**: User and team management
- **Imports/Exports**: Batch data operations

### Marketing APIs
- **Marketing Events**: Event management and tracking
- **Transactional Email**: Send single emails
- **Marketing Emails**: Campaign email management
- **Forms**: Form submissions
- **Campaigns**: Marketing campaign tracking

### Conversations APIs
- **Visitor Identification**: Track website visitors
- **Custom Channels**: Custom messaging channels

### Automation APIs
- **Workflows**: Automation workflow management

### CMS APIs
- **Blog Posts**: Create and manage blog content
- **Blog Authors**: Author profiles
- **Pages**: Landing and site pages
- **Domains**: Domain management
- **URL Redirects**: Redirect rules
- **HubDB**: Database tables
- **Source Code**: File management
- **Site Search**: Search configuration
- **Media Bridge**: Media integration

### Business Management
- **Webhooks**: Subscribe to HubSpot events
- **Events**: Custom event tracking
- **Files**: File upload and management
- **Business Units**: Multi-business unit support
- **Schemas**: Custom object schemas
- **Timeline**: Custom timeline events

### Settings & Configuration
- **Account Info**: Account details and configuration
- **User Provisioning**: User management
- **Multicurrency**: Currency settings
- **Tax Rates**: Tax configuration

### Extensions
- **Calling**: Call integration
- **CRM Cards**: Custom CRM cards
- **Video Conferencing**: Meeting integration
- **Transcription**: Call transcription

## Mock Server Architecture

The mock server uses an in-memory repository pattern:

### Key Components

1. **HubSpotMockServer**: Main server class that hosts the ASP.NET Core web application
2. **ApiRoutes.*.cs**: Partial classes containing route registrations for each API domain
3. **Repositories**: In-memory stores for different entity types (thread-safe)
4. **API Models**: DTOs matching HubSpot's API contracts

### Design Principles

- **Stateful**: All data persists for the lifetime of the server instance
- **Realistic**: Mimics HubSpot's actual API behavior (validation, error responses, etc.)
- **Testable**: Easy to spin up/down for isolated test scenarios
- **Extensible**: Add new endpoints by extending ApiRoutes partial classes

### Example: Adding a New Endpoint

```csharp
// ApiRoutes.MyNewApi.cs
public partial class ApiRoutes
{
    public static void RegisterMyNewApi(WebApplication app)
    {
        var group = app.MapGroup("/my-api/v1");
        
        group.MapGet("/items", (MyRepository repo) => 
        {
            return Results.Ok(repo.GetAll());
        });
        
        group.MapPost("/items", (MyRepository repo, MyItem item) => 
        {
            var created = repo.Create(item);
            return Results.Created($"/my-api/v1/items/{created.Id}", created);
        });
    }
}

// In HubSpotMockServer.cs constructor:
ApiRoutes.RegisterMyNewApi(app);
```

## Testing Strategy

The test suite covers:
- All CRM standard objects (CRUD + search)
- Custom objects and schemas
- Associations between objects
- Batch operations
- Marketing emails and events
- Webhooks and events
- File operations
- CMS functionality
- Business unit support
- Multi-version API support (V3, V202509, etc.)

Tests validate both:
1. Mock server behavior (correct responses, validation, etc.)
2. Generated Kiota client compatibility

## Authentication

The mock server accepts any authentication token - it doesn't validate tokens. This allows for easy testing without real HubSpot credentials.

For production use with the real HubSpot API:
```csharp
var client = new HubSpotClient("your-production-access-token");
```

## Related Links

- [HubSpot API Documentation](https://developers.hubspot.com/docs/api/overview)
- [Microsoft Kiota](https://learn.microsoft.com/en-us/openapi/kiota/overview)
- [OpenAPI Specification](https://www.openapis.org/)

## Tips & Tricks

### Debugging Tests
The mock server runs on a random port for each test to avoid conflicts. Access the URI via:
```csharp
Console.WriteLine($"Mock server running at: {_mockServer.Uri}");
```

### Resetting State Between Tests
Each test should create its own `HubSpotMockServer` instance to ensure isolation:
```csharp
public async Task InitializeAsync()
{
    _mockServer = await HubSpotMockServer.StartNew();
}
```

### Working with Search
The mock server supports HubSpot's search API with filters, sorting, and pagination:
```csharp
var searchRequest = new PublicObjectSearchRequest
{
    FilterGroups = new List<FilterGroup>
    {
        new FilterGroup
        {
            Filters = new List<Filter>
            {
                new Filter { PropertyName = "email", Operator = "EQ", Value = "test@example.com" }
            }
        }
    }
};

var results = await client.Crm.V3.Objects.Contacts.Search.PostAsync(searchRequest);
```

### Handling Associations
Create associations between objects:
```csharp
// Associate a contact with a company
await client.Crm.V4.Objects.Contacts[contactId].Associations.Companies[companyId]
    .PutAsync(new[] 
    { 
        new AssociationSpec { AssociationTypeId = 1 } // contact_to_company
    });
```
