using AccountClient = DamianH.HubSpot.KiotaClient.Account.AccountInfo.V202609.HubSpotAccountAccountInfoV202609Client;
using AssociationsClient = DamianH.HubSpot.KiotaClient.CRM.Associations.V202609.HubSpotCRMAssociationsV202609Client;
using ContactsClient = DamianH.HubSpot.KiotaClient.CRM.Contacts.V202609.HubSpotCRMContactsV202609Client;
using MetaOriginsClient = DamianH.HubSpot.KiotaClient.Meta.Origins.V202609.HubSpotMetaOriginsV202609Client;
using PropertiesClient = DamianH.HubSpot.KiotaClient.CRM.Properties.V202609.HubSpotCRMPropertiesV202609Client;
using MarketingSingleSendClient = DamianH.HubSpot.KiotaClient.Marketing.Singlesend.V202609.HubSpotMarketingSinglesendV202609Client;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;
using Shouldly;

namespace DamianH.HubSpot.MockServer;

public sealed class V202609RouteAliasKiotaTests : IAsyncLifetime
{
    private HubSpotMockServer _server = null!;
    private AccountClient _accountClient = null!;
    private AssociationsClient _associationsClient = null!;
    private ContactsClient _contactsClient = null!;
    private MetaOriginsClient _metaOriginsClient = null!;
    private PropertiesClient _propertiesClient = null!;
    private MarketingSingleSendClient _marketingSingleSendClient = null!;

    public async ValueTask InitializeAsync()
    {
        _server = await HubSpotMockServer.StartNew();
        var requestAdapter = new HttpClientRequestAdapter(new AnonymousAuthenticationProvider())
        {
            BaseUrl = _server.Uri.ToString()
        };
        _accountClient = new AccountClient(requestAdapter);
        _associationsClient = new AssociationsClient(requestAdapter);
        _contactsClient = new ContactsClient(requestAdapter);
        _metaOriginsClient = new MetaOriginsClient(requestAdapter);
        _propertiesClient = new PropertiesClient(requestAdapter);
        _marketingSingleSendClient = new MarketingSingleSendClient(requestAdapter);
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Can_get_account_details()
    {
        var result = await _accountClient.AccountInfo.TwoZeroTwoSixZeroNine.Details.GetAsync();

        result.ShouldNotBeNull();
    }

    [Fact]
    public async Task Can_list_crm_objects()
    {
        var result = await _contactsClient.Crm.Objects.TwoZeroTwoSixZeroNine.Contacts.GetAsync();

        result.ShouldNotBeNull();
        result.Results.ShouldNotBeNull();
    }

    [Fact]
    public async Task Can_list_properties()
    {
        var result = await _propertiesClient.Crm.Properties.TwoZeroTwoSixZeroNine["contacts"].GetAsync();

        result.ShouldNotBeNull();
        result.Results.ShouldNotBeNull();
    }

    [Fact]
    public async Task Can_batch_archive_associations()
    {
        await _associationsClient.Crm.Associations.TwoZeroTwoSixZeroNine["contacts"]["companies"]
            .Batch.Archive.PostAsync(
                new DamianH.HubSpot.KiotaClient.CRM.Associations.V202609.Models.BatchInputPublicAssociationMultiArchive
                {
                    Inputs =
                    [
                        new DamianH.HubSpot.KiotaClient.CRM.Associations.V202609.Models.PublicAssociationMultiArchive
                        {
                            From = new DamianH.HubSpot.KiotaClient.CRM.Associations.V202609.Models.PublicObjectId
                            {
                                Id = "1"
                            },
                            To =
                            [
                                new DamianH.HubSpot.KiotaClient.CRM.Associations.V202609.Models.PublicObjectId
                                {
                                    Id = "2"
                                }
                            ]
                        }
                    ]
                });
    }

    [Fact]
    public async Task Can_list_ip_ranges()
    {
        var result = await _metaOriginsClient.Meta.NetworkOrigins.TwoZeroTwoSixZeroNine.IpRanges.GetAsync();

        result.ShouldNotBeNull();
        result.Results.ShouldNotBeNull();
    }

    [Fact]
    public async Task Can_send_single_email()
    {
        var result = await _marketingSingleSendClient.Marketing.EmailCampaigns.TwoZeroTwoSixZeroNine.SingleSend.PostAsync(
            new DamianH.HubSpot.KiotaClient.Marketing.Singlesend.V202609.Models.PublicSingleSendRequestEgg
            {
                EmailId = 12345L,
                Message = new DamianH.HubSpot.KiotaClient.Marketing.Singlesend.V202609.Models.PublicSingleSendEmail
                {
                    To = "test@example.com"
                }
            });

        result.ShouldNotBeNull();
        result.StatusId.ShouldNotBeNullOrEmpty();
    }
}
