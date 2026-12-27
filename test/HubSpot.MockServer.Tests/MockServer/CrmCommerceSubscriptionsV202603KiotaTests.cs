using DamianH.HubSpot.KiotaClient.V202603.CRM.CustomObjects;
using DamianH.HubSpot.KiotaClient.V202603.CRM.CustomObjects.Models;
using DamianH.HubSpot.KiotaClient.V202603.CRM.Models;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;
using Shouldly;

namespace DamianH.HubSpot.MockServer;

public sealed class CrmCommerceSubscriptionsV202603KiotaTests : IAsyncLifetime
{
    private HubSpotMockServer _server = null!;
    private HubSpotCRMCustomObjectsClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _server = await HubSpotMockServer.StartNew();
        var requestAdapter = new HttpClientRequestAdapter(new AnonymousAuthenticationProvider())
        {
            BaseUrl = _server.Uri.ToString()
        };
        _client = new HubSpotCRMCustomObjectsClient(requestAdapter);
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Can_create_commerce_subscription()
    {
        var result = await _client.Crm.Objects.TwoZeroTwoSixZeroThree["commerce_subscriptions"].PostAsync(
            new SimplePublicObjectInputForCreate
            {
                Properties = new SimplePublicObjectInputForCreate_properties
                {
                    AdditionalData = new Dictionary<string, object> { { "name", "Test CommerceSubscriptions" } }
                }
            });

        result.ShouldNotBeNull();
        result.Id.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Can_list_commerce_subscriptions()
    {
        var result = await _client.Crm.Objects.TwoZeroTwoSixZeroThree["commerce_subscriptions"].GetAsync();

        result.ShouldNotBeNull();
        result.Results.ShouldNotBeNull();
    }
}
