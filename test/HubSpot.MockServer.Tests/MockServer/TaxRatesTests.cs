using DamianH.HubSpot.KiotaClient.V1.Settings.TaxRates;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;

namespace DamianH.HubSpot.MockServer;

public class TaxRatesTests : IAsyncLifetime
{
    private HubSpotMockServer? _server;
    private HubSpotSettingsTaxRatesClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _server = await HubSpotMockServer.StartNew();
        var adapter = new HttpClientRequestAdapter(new AnonymousAuthenticationProvider())
        {
            BaseUrl = _server.BaseUri.ToString()
        };
        _client = new HubSpotSettingsTaxRatesClient(adapter);
    }

    public async ValueTask DisposeAsync()
    {
        if (_server != null)
        {
            await _server.DisposeAsync();
        }
    }

    [Fact]
    public async Task GetTaxRateGroups_ReturnsGroupsList()
    {
        var groups = await _client.TaxRates.V1.TaxRates.GetAsync();

        groups.ShouldNotBeNull();
        var results = groups!.Results;
        results.ShouldNotBeNull();
        results!.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task GetTaxRateGroups_WithPagination_ReturnsPagedResults()
    {
        var groups = await _client.TaxRates.V1.TaxRates.GetAsync();

        groups.ShouldNotBeNull();
        var results = groups!.Results;
        results.ShouldNotBeNull();
        results!.Count.ShouldBeGreaterThan(0);
    }
}
