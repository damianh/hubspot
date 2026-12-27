using DamianH.HubSpot.KiotaClient.V202603.CRM.CustomObjects;
using DamianH.HubSpot.KiotaClient.V202603.CRM.CustomObjects.Models;
using DamianH.HubSpot.KiotaClient.V202603.CRM.Models;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;
using Shouldly;

namespace DamianH.HubSpot.MockServer;

public sealed class CrmFeedbackSubmissionsV202603KiotaTests : IAsyncLifetime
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
    public async Task Can_create_feedback_submission()
    {
        var result = await _client.Crm.Objects.TwoZeroTwoSixZeroThree["feedback_submissions"].PostAsync(
            new SimplePublicObjectInputForCreate
            {
                Properties = new SimplePublicObjectInputForCreate_properties
                {
                    AdditionalData = new Dictionary<string, object> { { "name", "Test Submission" } }
                }
            });

        result.ShouldNotBeNull();
        result.Id.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Can_list_feedback_submissions()
    {
        var result = await _client.Crm.Objects.TwoZeroTwoSixZeroThree["feedback_submissions"].GetAsync();

        result.ShouldNotBeNull();
        result.Results.ShouldNotBeNull();
    }
}
