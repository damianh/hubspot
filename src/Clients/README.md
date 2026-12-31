# DamianH.HubSpot.KiotaClient.*

Strongly-typed .NET clients for the HubSpot REST API, generated with
[Microsoft Kiota](https://learn.microsoft.com/en-us/openapi/kiota/overview) from
[HubSpot's official OpenAPI catalog](https://api.hubspot.com/public/api/spec/v1/specs).

Each HubSpot API domain (CRM, CMS, Marketing, ...) at each API version is its own package, so you only take what you use:

| Package | Contents |
|---|---|
| `DamianH.HubSpot.KiotaClient.{Version}.{Domain}` | Every area of one domain at one version, e.g. `DamianH.HubSpot.KiotaClient.V3.CRM` (Contacts, Companies, Deals, ...). Each area keeps its own namespace, `DamianH.HubSpot.KiotaClient.{Version}.{Domain}.{Area}`. |
| `DamianH.HubSpot.KiotaClient.{Version}` | Meta-package referencing every domain package for one API version, e.g. `DamianH.HubSpot.KiotaClient.V202609`. |

Versions: `V1`, `V3`, `V4` are HubSpot's legacy versions (they evolve in place); `V202509`, `V202603`, `V202609`, …
are date-based snapshots; `V202703beta` and other preview versions are published as NuGet prereleases.

Client class names omit the version (`HubSpotCRMCompaniesClient`); moving to another API version means changing the
package and the `using` directive.

Models that are identical in every area of a domain that defines them (`ErrorDetail`, `ForwardPaging`,
`SimplePublicObject`, ...) live once in the domain's shared namespace,
`DamianH.HubSpot.KiotaClient.{Version}.{Domain}.Models`; area-specific models stay in
`DamianH.HubSpot.KiotaClient.{Version}.{Domain}.{Area}.Models`. A model name never exists in both, so importing both
namespaces is unambiguous.

Every package depends only on `Microsoft.Kiota.Bundle` (abstractions, HttpClient adapter and serializers).

## Install

```bash
dotnet add package DamianH.HubSpot.KiotaClient.V3.CRM
```

Requires .NET 10.0 or later.

## Usage

```csharp
using DamianH.HubSpot.KiotaClient.V3.CRM.Companies;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;

sealed class HubSpotTokenProvider : IAccessTokenProvider
{
    public AllowedHostsValidator AllowedHostsValidator { get; } = new();
    public Task<string> GetAuthorizationTokenAsync(
        Uri uri,
        Dictionary<string, object>? additionalAuthenticationContext = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult("your-hubspot-access-token");
}

var authProvider = new BaseBearerTokenAuthenticationProvider(new HubSpotTokenProvider());
var adapter = new HttpClientRequestAdapter(authProvider) { BaseUrl = "https://api.hubapi.com" };
var client = new HubSpotCRMCompaniesClient(adapter);

var company = await client.Crm.V3.Objects.Companies.PostAsync(new()
{
    Properties = new() { AdditionalData = new Dictionary<string, object> { ["name"] = "Acme Corp" } }
});
```

Pair with `DamianH.HubSpot.MockServer` to test without calling the real HubSpot API.

For paginated operations, take `Paging.Next.After` from the response and pass it
unchanged to the same operation. For example, using the `client` above:

```csharp
var companies = client.Crm.V3.Objects.Companies;
var first = await companies.GetAsync(q => q.QueryParameters.Limit = 10);
if (first?.Paging?.Next?.After is { } after)
{
    var next = await companies.GetAsync(q =>
    {
        q.QueryParameters.Limit = 10;
        q.QueryParameters.After = after;
    });
    // Process next?.Results here.
}
```

The [mock-server samples](../../sample/Sample/GettingStartedSamples.cs) exercise
both pages without requiring credentials.

## Dependency injection

Each version/domain package includes keyed and unkeyed registrations in the package's namespace. For example, `DamianH.HubSpot.KiotaClient.V3.CRM` provides `AddHubSpotCRMContactsClientV3()` and `AddKeyedHubSpotCRMContactsClientV3("portal")`. The methods resolve the corresponding `IRequestAdapter` from DI and call the client constructor directly.

Register the adapter yourself or use the [shared DI package](../HubSpot.KiotaClient.Extensions.DependencyInjection/README.md) to configure HTTP, authentication, and portals.

## Generation notes

Before generation, structurally identical inline `enum`/`oneOf`/`anyOf` schemas that HubSpot repeats within a
specification are hoisted into one shared named type (for example `Status`, `Language`, or
`PropertyExpression` in CMS Media Bridge), so each appears once instead of once per property. After generation, models
whose copies are identical across a domain's areas (ignoring doc comments) are moved into the shared `Models`
namespace.

See the [repository](https://github.com/damianh/hubspot) for the full package list, versioning policy and
regeneration instructions.
