using DamianH.HubSpot.KiotaClient.V4.CommunicationPreferences.Subscriptions;
using DamianH.HubSpot.KiotaClient.V4.CommunicationPreferences.Subscriptions.Models;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;
using Shouldly;

namespace DamianH.HubSpot.MockServer;

public sealed class CommunicationPreferencesV4KiotaTests : IAsyncLifetime
{
    private HubSpotMockServer _server = null!;
    private HubSpotCommunicationPreferencesSubscriptionsClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _server = await HubSpotMockServer.StartNew();
        var requestAdapter = new HttpClientRequestAdapter(new AnonymousAuthenticationProvider())
        {
            BaseUrl = _server.Uri.ToString()
        };
        _client = new HubSpotCommunicationPreferencesSubscriptionsClient(requestAdapter);
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Can_list_v4_definitions()
    {
        var result = await _client.CommunicationPreferences.V4.Definitions.GetAsync();
        result.ShouldNotBeNull();
    }

    [Fact]
    public async Task Can_get_v4_status_for_subscriber()
    {
        var result = await _client.CommunicationPreferences.V4.Statuses["test@example.com"].GetAsync(rc =>
        {
            rc.QueryParameters.ChannelAsChannel = Channel.EMAIL;
        });
        result.ShouldNotBeNull();
    }
}
