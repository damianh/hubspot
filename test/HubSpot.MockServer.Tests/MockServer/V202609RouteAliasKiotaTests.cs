using AccountClient = DamianH.HubSpot.KiotaClient.V202609.Account.AccountInfo.HubSpotAccountAccountInfoClient;
using AssociationsClient = DamianH.HubSpot.KiotaClient.V202609.CRM.Associations.HubSpotCRMAssociationsClient;
using AssociationModels = DamianH.HubSpot.KiotaClient.V202609.CRM.Associations.Models;
using AssociationModelsShared = DamianH.HubSpot.KiotaClient.V202609.CRM.Models;
using ContactsClient = DamianH.HubSpot.KiotaClient.V202609.CRM.Contacts.HubSpotCRMContactsClient;
using ContactModels = DamianH.HubSpot.KiotaClient.V202609.CRM.Contacts.Models;
using ContactModelsShared = DamianH.HubSpot.KiotaClient.V202609.CRM.Models;
using DealSplitsClient = DamianH.HubSpot.KiotaClient.V202609.CRM.DealSplits.HubSpotCRMDealSplitsClient;
using DealSplitModels = DamianH.HubSpot.KiotaClient.V202609.CRM.DealSplits.Models;
using DealSplitModelsShared = DamianH.HubSpot.KiotaClient.V202609.CRM.Models;
using MarketingEventsClient = DamianH.HubSpot.KiotaClient.V202609.Marketing.MarketingEvents.HubSpotMarketingMarketingEventsClient;
using MarketingEventModels = DamianH.HubSpot.KiotaClient.V202609.Marketing.MarketingEvents.Models;
using MarketingSingleSendClient = DamianH.HubSpot.KiotaClient.V202609.Marketing.Singlesend.HubSpotMarketingSinglesendClient;
using MetaOriginsClient = DamianH.HubSpot.KiotaClient.V202609.Meta.Origins.HubSpotMetaOriginsClient;
using PropertiesClient = DamianH.HubSpot.KiotaClient.V202609.CRM.Properties.HubSpotCRMPropertiesClient;
using PropertyValidationsClient = DamianH.HubSpot.KiotaClient.V202609.CRM.PropertyValidations.HubSpotCRMPropertyValidationsClient;
using ValidationModels = DamianH.HubSpot.KiotaClient.V202609.CRM.PropertyValidations.Models;
using VideoConferencingClient = DamianH.HubSpot.KiotaClient.V202609.CRM.VideoConferencingExtension.HubSpotCRMVideoConferencingExtensionClient;
using VideoConferencingModels = DamianH.HubSpot.KiotaClient.V202609.CRM.VideoConferencingExtension.Models;
using Microsoft.Kiota.Abstractions;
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
    private DealSplitsClient _dealSplitsClient = null!;
    private MarketingEventsClient _marketingEventsClient = null!;
    private VideoConferencingClient _videoConferencingClient = null!;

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
        _dealSplitsClient = new DealSplitsClient(requestAdapter);
        _marketingEventsClient = new MarketingEventsClient(requestAdapter);
        _videoConferencingClient = new VideoConferencingClient(requestAdapter);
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
        savedRule.RuleType.ShouldBe(ValidationModels.RuleType.MAX_LENGTH);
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
            Properties = new ContactModelsShared.SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object> { ["email"] = "delete@example.com" }
            }
        });
        contact.ShouldNotBeNull();
        contact.Id.ShouldNotBeNull();

        await contacts.GdprDelete.PostAsync(new ContactModelsShared.PublicGdprDeleteInput { ObjectId = contact.Id });

        var archived = await contacts[contact.Id].GetAsync(config => config.QueryParameters.Archived = true);
        archived.ShouldNotBeNull();
        archived.Archived.ShouldBe(true);
    }

    [Fact]
    public async Task Can_list_and_batch_archive_object_associations()
    {
        var batch = _associationsClient.Crm.Associations.TwoZeroTwoSixZeroNine["contacts"]["companies"].Batch;
        var associations = _associationsClient.Crm.Objects.TwoZeroTwoSixZeroNine["contacts"]["1"].Associations["companies"];
        var from = new AssociationModelsShared.PublicObjectId { Id = "1" };
        var to = new AssociationModelsShared.PublicObjectId { Id = "2" };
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
                            AssociationCategory = AssociationModelsShared.Category.HUBSPOT_DEFINED,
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
    public async Task Can_create_and_rename_association_label()
    {
        var labels = _associationsClient.Crm.Associations.TwoZeroTwoSixZeroNine["contacts"]["companies"].Labels;
        var created = await labels.PostAsync(new AssociationModelsShared.PublicAssociationDefinitionCreateRequest
        {
            Name = "account_manager",
            Label = "Account manager"
        });
        created.ShouldNotBeNull();
        created.Results.ShouldNotBeNull();
        var definition = created.Results.Single();
        definition.TypeId.ShouldNotBeNull();
        definition.Label.ShouldBe("Account manager");
        definition.Category.ShouldBe(AssociationModelsShared.Category.USER_DEFINED);

        await labels.PutAsync(new AssociationModelsShared.PublicAssociationDefinitionUpdateRequest
        {
            AssociationTypeId = definition.TypeId,
            Label = "Account lead"
        });

        var listed = await labels.GetAsync();
        listed.ShouldNotBeNull();
        listed.Results.ShouldNotBeNull();
        listed.Results.Single(label => label.TypeId == definition.TypeId).Label.ShouldBe("Account lead");
    }

    [Fact]
    public async Task Can_batch_upsert_and_read_deal_splits()
    {
        var batch = _dealSplitsClient.DealSplits.TwoZeroTwoSixZeroNine.Batch;
        var deal = new DealSplitModels.PublicDealSplitsCreateRequest
        {
            Id = 123,
            Splits =
            [
                new DealSplitModels.PublicDealSplitInput { OwnerId = 50, Percentage = 0.4 },
                new DealSplitModels.PublicDealSplitInput { OwnerId = 60, Percentage = 0.6 }
            ]
        };
        var request = new DealSplitModels.PublicDealSplitsBatchCreateRequest { Inputs = [deal] };
        var created = await batch.Upsert.PostAsync(request);
        created.ShouldNotBeNull();
        created.Results.ShouldNotBeNull();
        var createdDeal = created.Results.Single();
        createdDeal.Id.ShouldBe("123");
        createdDeal.Splits.ShouldNotBeNull();
        createdDeal.Splits.Count.ShouldBe(2);

        deal.Splits = [new DealSplitModels.PublicDealSplitInput { OwnerId = 60, Percentage = 1 }];
        await batch.Upsert.PostAsync(request);

        var read = await batch.Read.PostAsync(new DealSplitModels.BatchInputPublicObjectId
        {
            Inputs = [new DealSplitModelsShared.PublicObjectId { Id = "123" }]
        });
        read.ShouldNotBeNull();
        read.Results.ShouldNotBeNull();
        var readDeal = read.Results.Single();
        readDeal.Id.ShouldBe("123");
        readDeal.Splits.ShouldNotBeNull();
        var split = readDeal.Splits.Single();
        split.Properties.ShouldNotBeNull();
        split.Properties.AdditionalData.ShouldContainKeyAndValue("hubspot_owner_id", "60");
        split.Properties.AdditionalData.ShouldContainKeyAndValue("hs_split_percentage", "1");
    }

    [Fact]
    public async Task Can_list_created_marketing_events()
    {
        var marketingEvents = _marketingEventsClient.Marketing.MarketingEvents.TwoZeroTwoSixZeroNine;
        await marketingEvents.Events.PostAsync(new MarketingEventModels.MarketingEventCreateRequestParams
        {
            EventName = "Mock conference",
            EventOrganizer = "Test organizer"
        });

        var listed = await marketingEvents.GetAsync();
        listed.ShouldNotBeNull();
        listed.Results.ShouldNotBeNull();
        var marketingEvent = listed.Results.Single();
        marketingEvent.EventName.ShouldBe("Mock conference");
        marketingEvent.ObjectId.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Can_put_get_and_delete_video_conferencing_settings()
    {
        var settings = _videoConferencingClient.Crm.Extensions.Videoconferencing.TwoZeroTwoSixZeroNine.Settings[123];
        var callbacks = new VideoConferencingModels.ExternalSettings
        {
            CreateMeetingUrl = "https://example.com/create",
            DeleteMeetingUrl = "https://example.com/delete",
            FetchAccountsUri = "https://example.com/accounts",
            UpdateMeetingUrl = "https://example.com/update",
            UserVerifyUrl = "https://example.com/verify"
        };
        var saved = await settings.PutAsync(callbacks);
        saved.ShouldNotBeNull();
        saved.CreateMeetingUrl.ShouldBe(callbacks.CreateMeetingUrl);

        var read = await settings.GetAsync();
        read.ShouldNotBeNull();
        read.DeleteMeetingUrl.ShouldBe(callbacks.DeleteMeetingUrl);
        read.FetchAccountsUri.ShouldBe(callbacks.FetchAccountsUri);
        read.UpdateMeetingUrl.ShouldBe(callbacks.UpdateMeetingUrl);
        read.UserVerifyUrl.ShouldBe(callbacks.UserVerifyUrl);

        await settings.DeleteAsync();
        var missing = await Should.ThrowAsync<ApiException>(() => settings.GetAsync());
        missing.ResponseStatusCode.ShouldBe(404);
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
            new DamianH.HubSpot.KiotaClient.V202609.Marketing.Models.PublicSingleSendRequestEgg
            {
                EmailId = 12345L,
                Message = new DamianH.HubSpot.KiotaClient.V202609.Marketing.Models.PublicSingleSendEmail
                {
                    To = "test@example.com"
                }
            });

        result.ShouldNotBeNull();
        result.StatusId.ShouldNotBeNullOrEmpty();
    }
}
