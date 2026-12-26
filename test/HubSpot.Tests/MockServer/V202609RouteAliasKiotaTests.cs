using AccountClient = DamianH.HubSpot.KiotaClient.Account.AccountInfo.V202609.HubSpotAccountAccountInfoV202609Client;
using AssociationsClient = DamianH.HubSpot.KiotaClient.CRM.Associations.V202609.HubSpotCRMAssociationsV202609Client;
using AssociationModels = DamianH.HubSpot.KiotaClient.CRM.Associations.V202609.Models;
using ContactsClient = DamianH.HubSpot.KiotaClient.CRM.Contacts.V202609.HubSpotCRMContactsV202609Client;
using ContactModels = DamianH.HubSpot.KiotaClient.CRM.Contacts.V202609.Models;
using MarketingSingleSendClient = DamianH.HubSpot.KiotaClient.Marketing.Singlesend.V202609.HubSpotMarketingSinglesendV202609Client;
using MetaOriginsClient = DamianH.HubSpot.KiotaClient.Meta.Origins.V202609.HubSpotMetaOriginsV202609Client;
using PropertiesClient = DamianH.HubSpot.KiotaClient.CRM.Properties.V202609.HubSpotCRMPropertiesV202609Client;
using PropertyValidationsClient = DamianH.HubSpot.KiotaClient.CRM.PropertyValidations.V202609.HubSpotCRMPropertyValidationsV202609Client;
using ValidationModels = DamianH.HubSpot.KiotaClient.CRM.PropertyValidations.V202609.Models;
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
    private PropertyValidationsClient _propertyValidationsClient = null!;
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
        _propertyValidationsClient = new PropertyValidationsClient(requestAdapter);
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
    public async Task Can_read_updated_property_validation_rules()
    {
        var objectRules = _propertyValidationsClient.Crm.PropertyValidations.TwoZeroTwoSixZeroNine["0-1"];
        var propertyRules = objectRules["email"];
        var rule = propertyRules.RuleType["MAX_LENGTH"];

        await rule.PutAsync(new ValidationModels.PublicPropertyValidationRuleUpdate
        {
            RuleArguments = ["80"],
            ShouldApplyNormalization = true
        });
        await rule.PutAsync(new ValidationModels.PublicPropertyValidationRuleUpdate { RuleArguments = ["100"] });

        var savedRule = await rule.GetAsync();
        savedRule.ShouldNotBeNull();
        savedRule.RuleType.ShouldBe(ValidationModels.PublicPropertyValidationRule_ruleType.MAX_LENGTH);
        savedRule.RuleArguments.ShouldNotBeNull();
        savedRule.RuleArguments.Single().ShouldBe("100");
        savedRule.ShouldApplyNormalization.ShouldBe(true);

        var propertyResult = await propertyRules.GetAsync();
        propertyResult.ShouldNotBeNull();
        propertyResult.Results.ShouldNotBeNull();
        propertyResult.Results.Single().RuleType.ShouldBe(savedRule.RuleType);

        var objectResult = await objectRules.GetAsync();
        objectResult.ShouldNotBeNull();
        objectResult.Results.ShouldNotBeNull();
        var property = objectResult.Results.Single();
        property.PropertyName.ShouldBe("email");
        property.PropertyValidationRules.ShouldNotBeNull();
        property.PropertyValidationRules.Single().RuleType.ShouldBe(savedRule.RuleType);
    }

    [Fact]
    public async Task Can_gdpr_delete_contact()
    {
        var contacts = _contactsClient.Crm.Objects.TwoZeroTwoSixZeroNine.Contacts;
        var contact = await contacts.PostAsync(new ContactModels.SimplePublicObjectInputForCreate
        {
            Properties = new ContactModels.SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object> { ["email"] = "delete@example.com" }
            }
        });
        contact.ShouldNotBeNull();
        contact.Id.ShouldNotBeNull();

        await contacts.GdprDelete.PostAsync(new ContactModels.PublicGdprDeleteInput { ObjectId = contact.Id });

        var archived = await contacts[contact.Id].GetAsync(config => config.QueryParameters.Archived = true);
        archived.ShouldNotBeNull();
        archived.Archived.ShouldBe(true);
    }

    [Fact]
    public async Task Can_list_and_batch_archive_object_associations()
    {
        var batch = _associationsClient.Crm.Associations.TwoZeroTwoSixZeroNine["contacts"]["companies"].Batch;
        var associations = _associationsClient.Crm.Objects.TwoZeroTwoSixZeroNine["contacts"]["1"].Associations["companies"];
        var from = new AssociationModels.PublicObjectId { Id = "1" };
        var to = new AssociationModels.PublicObjectId { Id = "2" };
        await batch.Create.PostAsync(new AssociationModels.BatchInputPublicAssociationMultiPost
        {
            Inputs =
            [
                new AssociationModels.PublicAssociationMultiPost
                {
                    From = from,
                    To = to,
                    Types =
                    [
                        new AssociationModels.AssociationSpec
                        {
                            AssociationCategory = AssociationModels.AssociationSpec_associationCategory.HUBSPOT_DEFINED,
                            AssociationTypeId = 1
                        }
                    ]
                }
            ]
        });

        var beforeArchive = await associations.GetAsync();
        beforeArchive.ShouldNotBeNull();
        beforeArchive.Results.ShouldNotBeNull();
        beforeArchive.Results.Single().ToObjectId.ShouldBe(to.Id);

        await batch.Archive.PostAsync(new AssociationModels.BatchInputPublicAssociationMultiArchive
        {
            Inputs = [new AssociationModels.PublicAssociationMultiArchive { From = from, To = [to] }]
        });

        var afterArchive = await associations.GetAsync();
        afterArchive.ShouldNotBeNull();
        afterArchive.Results.ShouldNotBeNull();
        afterArchive.Results.ShouldBeEmpty();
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
