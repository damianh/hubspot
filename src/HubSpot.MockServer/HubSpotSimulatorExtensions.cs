using System.Text.Json.Serialization;
using DamianH.HubSpot.MockServer.Apis.Models;
using DamianH.HubSpot.MockServer.Commands;
using DamianH.HubSpot.MockServer.ControlPlane;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Engines;
using DamianH.HubSpot.MockServer.Events;
using DamianH.HubSpot.MockServer.Extensions;
using DamianH.HubSpot.MockServer.Objects;
using DamianH.HubSpot.MockServer.Policies;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Seeds;
using DamianH.HubSpot.MockServer.Repositories.AccountInfo;
using DamianH.HubSpot.MockServer.Repositories.Association;
using DamianH.HubSpot.MockServer.Repositories.Automation;
using DamianH.HubSpot.MockServer.Repositories.Blog;
using DamianH.HubSpot.MockServer.Repositories.BusinessUnit;
using DamianH.HubSpot.MockServer.Repositories.CallingExtension;
using DamianH.HubSpot.MockServer.Repositories.Campaign;
using DamianH.HubSpot.MockServer.Repositories.ContentAudit;
using DamianH.HubSpot.MockServer.Repositories.Conversation;
using DamianH.HubSpot.MockServer.Repositories.CrmCard;
using DamianH.HubSpot.MockServer.Repositories.Currency;
using DamianH.HubSpot.MockServer.Repositories.CustomChannel;
using DamianH.HubSpot.MockServer.Repositories.DealSplit;
using DamianH.HubSpot.MockServer.Repositories.Domain;
using DamianH.HubSpot.MockServer.Repositories.Event;
using DamianH.HubSpot.MockServer.Repositories.Export;
using DamianH.HubSpot.MockServer.Repositories.FeatureFlag;
using DamianH.HubSpot.MockServer.Repositories.File;
using DamianH.HubSpot.MockServer.Repositories.HubDb;
using DamianH.HubSpot.MockServer.Repositories.Import;
using DamianH.HubSpot.MockServer.Repositories.LimitsTracking;
using DamianH.HubSpot.MockServer.Repositories.List;
using DamianH.HubSpot.MockServer.Repositories.MarketingEmail;
using DamianH.HubSpot.MockServer.Repositories.MarketingEvent;
using DamianH.HubSpot.MockServer.Repositories.MediaBridge;
using DamianH.HubSpot.MockServer.Repositories.ObjectLibrary;
using DamianH.HubSpot.MockServer.Repositories.Owner;
using DamianH.HubSpot.MockServer.Repositories.Page;
using DamianH.HubSpot.MockServer.Repositories.Pipeline;
using DamianH.HubSpot.MockServer.Repositories.PropertyDefinition;
using DamianH.HubSpot.MockServer.Repositories.PropertyValidation;
using DamianH.HubSpot.MockServer.Repositories.SchedulerMeeting;
using DamianH.HubSpot.MockServer.Repositories.Schema;
using DamianH.HubSpot.MockServer.Repositories.Sequence;
using DamianH.HubSpot.MockServer.Repositories.SingleSend;
using DamianH.HubSpot.MockServer.Repositories.SiteSearch;
using DamianH.HubSpot.MockServer.Repositories.SourceCode;
using DamianH.HubSpot.MockServer.Repositories.Subscription;
using DamianH.HubSpot.MockServer.Repositories.Tag;
using DamianH.HubSpot.MockServer.Repositories.TaxRate;
using DamianH.HubSpot.MockServer.Repositories.Timeline;
using DamianH.HubSpot.MockServer.Repositories.TransactionalEmail;
using DamianH.HubSpot.MockServer.Repositories.Transcription;
using DamianH.HubSpot.MockServer.Repositories.UrlMapping;
using DamianH.HubSpot.MockServer.Repositories.UrlRedirect;
using DamianH.HubSpot.MockServer.Repositories.UserProvisioning;
using DamianH.HubSpot.MockServer.Repositories.VideoConferencing;
using DamianH.HubSpot.MockServer.Repositories.VisitorIdentification;
using DamianH.HubSpot.MockServer.Repositories.Webhook;
using DamianH.HubSpot.MockServer.Routes;
using DamianH.HubSpot.MockServer.Storage;
using DamianH.HubSpot.MockServer.Webhooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DamianH.HubSpot.MockServer;

public static class HubSpotSimulatorExtensions
{
    public static IServiceCollection AddHubSpotSimulator(
        this IServiceCollection services,
        Action<HubSpotSimulatorOptions>? configure = null)
    {
        var options = new HubSpotSimulatorOptions();
        configure?.Invoke(options);

        services
            .AddHttpClient()
            .AddHttpClient("HubSpotExtensionProxy")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false
            });

        services
            .AddSingleton(options)
            .AddSingleton<PortalConcurrencyGate>()
            .AddSingleton(_ => new SimulatorClock(options.TimeProvider))
            .AddSingleton<TimeProvider>(sp => sp.GetRequiredService<SimulatorClock>())
            .AddSingleton<ObjectTypeRegistry>()
            .AddSingleton<CrmRecordStore>()
            .AddSingleton<AssociationGraph>()
            .AddSingleton<FilterCompiler>()
            .AddSingleton<DomainEventBus>()
            .AddSingleton<SimulatorOutbox>()
            .AddSingleton<CommandBus>()
            .AddSingleton<CalculatedPropertyEngine>()
            .AddSingleton<DynamicListEngine>()
            .AddSingleton(sp => new WorkflowEngine(
                sp.GetRequiredService<PortalConcurrencyGate>(),
                sp.GetRequiredService<ObjectTypeRegistry>(),
                sp.GetRequiredService<CrmRecordStore>(),
                sp.GetRequiredService<AssociationGraph>(),
                sp.GetRequiredService<FilterCompiler>(),
                sp.GetRequiredService<CommandBus>(),
                sp.GetRequiredService<DomainEventBus>(),
                sp.GetRequiredService<SimulatorOutbox>(),
                sp.GetRequiredService<ListRepository>(),
                sp.GetRequiredService<SimulatorClock>(),
                sp.GetRequiredService<IHttpClientFactory>()))
            .AddSingleton<TokenBucketRateLimiter>()
            .AddSingleton<FaultInjectionStore>()
            .AddSingleton<UiExtensionRegistry>()
            .AddSingleton(sp => new ExtensionFetchProxy(
                sp.GetRequiredService<PortalConcurrencyGate>(),
                sp.GetRequiredService<UiExtensionRegistry>(),
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<HubSpotSimulatorOptions>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<CrmRecordStore>(),
                sp.GetRequiredService<CrmCardRepository>()))
            .AddSingleton(sp => new SeedCatalog(
                sp.GetRequiredService<PortalConcurrencyGate>(),
                sp.GetRequiredService<PortalState>(),
                sp.GetRequiredService<ObjectTypeRegistry>(),
                sp.GetRequiredService<CommandBus>(),
                sp.GetRequiredService<CalculatedPropertyEngine>(),
                sp.GetRequiredService<DynamicListEngine>(),
                sp.GetRequiredService<WorkflowEngine>(),
                sp.GetRequiredService<ListRepository>(),
                sp.GetRequiredService<SimulatorClock>()))
            .AddSingleton<PortalState>()
            .AddSingleton<WebhookEventChannel>()
            .AddSingleton(sp => new WebhookDeliveryService(
                sp.GetRequiredService<PortalConcurrencyGate>(),
                sp.GetRequiredService<WebhookEventChannel>(),
                sp.GetRequiredService<WebhookRepository>(),
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<SimulatorOutbox>(),
                sp.GetRequiredService<ObjectTypeRegistry>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<HubSpotSimulatorOptions>()))
            .AddHostedService(sp => sp.GetRequiredService<WebhookDeliveryService>())
            // Backward-compatible legacy CRM repositories
            .AddSingleton<HubSpotObjectRepository>()
            .AddSingleton<HubSpotObjectIdGenerator>()
            .AddSingleton<AssociationRepository>()
            .AddSingleton<DealSplitRepository>()
            .AddSingleton<PropertyDefinitionRepository>()
            .AddSingleton<PipelineRepository>()
            .AddSingleton<SchemaRepository>()
            // Non-CRM repositories
            .AddSingleton<TransactionalEmailRepository>()
            .AddSingleton<WebhookRepository>()
            .AddSingleton<OwnerRepository>()
            .AddSingleton<ListRepository>()
            .AddSingleton<FileRepository>()
            .AddSingleton<EventRepository>()
            .AddSingleton<MarketingEventRepository>()
            .AddSingleton<MarketingEmailRepository>()
            .AddSingleton<CampaignRepository>()
            .AddSingleton<SingleSendRepository>()
            .AddSingleton<SubscriptionRepository>()
            .AddSingleton<ConversationRepository>()
            .AddSingleton<CustomChannelRepository>()
            .AddSingleton<VisitorIdentificationRepository>()
            .AddSingleton<ImportRepository>()
            .AddSingleton<ExportRepository>()
            .AddSingleton<TimelineRepository>()
            .AddSingleton<CallingExtensionRepository>()
            .AddSingleton<CrmCardRepository>()
            .AddSingleton<VideoConferencingRepository>()
            .AddSingleton<TranscriptionRepository>()
            .AddSingleton<SequenceRepository>()
            .AddSingleton<AutomationRepository>()
            .AddSingleton<AccountInfoRepository>()
            .AddSingleton<CurrencyRepository>()
            .AddSingleton<UserProvisioningRepository>()
            .AddSingleton<TaxRateRepository>()
            .AddSingleton<ObjectLibraryRepository>()
            .AddSingleton<PropertyValidationRepository>()
            .AddSingleton<FeatureFlagRepository>()
            .AddSingleton<LimitsTrackingRepository>()
            .AddSingleton<BusinessUnitRepository>()
            .AddSingleton<SchedulerMeetingRepository>()
            .AddSingleton<TagRepository>()
            .AddSingleton<BlogSettingsRepository>()
            .AddSingleton<BlogPostRepository>()
            .AddSingleton<BlogAuthorRepository>()
            .AddSingleton<ContentAuditRepository>()
            .AddSingleton<PageRepository>()
            .AddSingleton<DomainRepository>()
            .AddSingleton<UrlRedirectRepository>()
            .AddSingleton<UrlMappingRepository>()
            .AddSingleton<HubDbRepository>()
            .AddSingleton<SourceCodeRepository>()
            .AddSingleton<SiteSearchRepository>()
            .AddSingleton<MediaBridgeRepository>();

        // Snapshot participants
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<ObjectTypeRegistry>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<CrmRecordStore>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<AssociationGraph>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<ListRepository>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<WorkflowEngine>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<WebhookRepository>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<OwnerRepository>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<TimelineRepository>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<CrmCardRepository>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<UiExtensionRegistry>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<DomainEventBus>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<SimulatorOutbox>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<FileRepository>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<TransactionalEmailRepository>());
        services.AddSingleton<ISnapshotParticipant>(sp => sp.GetRequiredService<PropertyValidationRepository>());

        // Event subscribers
        services.AddSingleton<IDomainEventSubscriber>(sp => sp.GetRequiredService<CalculatedPropertyEngine>());
        services.AddSingleton<IDomainEventSubscriber>(sp => sp.GetRequiredService<DynamicListEngine>());
        services.AddSingleton<IDomainEventSubscriber>(sp => sp.GetRequiredService<WorkflowEngine>());
        services.AddSingleton<IDomainEventSubscriber>(sp => sp.GetRequiredService<WebhookDeliveryService>());

        services.AddEndpointsApiExplorer();

        services.ConfigureHttpJsonOptions(json =>
        {
            json.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            json.SerializerOptions.Converters.Add(new StringValueDictionaryConverter());
            json.SerializerOptions.PropertyNameCaseInsensitive = true;
        });

        return services;
    }

    public static WebApplication MapHubSpotSimulator(this WebApplication app)
    {
        // Portal-wide concurrency gate (coordinates API requests against exclusive snapshot/reset/seed operations)
        app.UseMiddleware<SimulatorConcurrencyMiddleware>();

        // Policy middleware (rate limiting + fault injection; skips /_sim and UI paths)
        app.UseMiddleware<SimulatorPolicyMiddleware>();

        // Wire all registered event subscribers into DomainEventBus
        var eventBus = app.Services.GetRequiredService<DomainEventBus>();
        foreach (var subscriber in app.Services.GetServices<IDomainEventSubscriber>())
        {
            eventBus.RegisterSubscriber(subscriber);
        }

        // Apply optional startup seed preset or JSON snapshot file
        var options = app.Services.GetRequiredService<HubSpotSimulatorOptions>();
        if (!string.IsNullOrWhiteSpace(options.SeedFilePath))
        {
            var portal = app.Services.GetRequiredService<PortalState>();
            portal.ImportJson(File.ReadAllText(options.SeedFilePath));
        }
        else if (!string.IsNullOrWhiteSpace(options.SeedPreset))
        {
            var seeds = app.Services.GetRequiredService<SeedCatalog>();
            seeds.ApplySeed(options.SeedPreset);
        }

        ApiRoutes.RegisterV202609RouteAliases(app);

        // Simulator control plane (/_sim/*) and UI Extensions
        ControlPlaneRoutes.MapControlPlane(app);
        ExtensionRoutes.MapExtensions(app);

        // Standard CRM objects
        ApiRoutes.RegisterCrmCompanies(app);
        ApiRoutes.RegisterCrmContacts(app);
        ApiRoutes.RegisterCrmDeals(app);
        ApiRoutes.RegisterCrmLineItems(app);
        ApiRoutes.RegisterCrmTickets(app);
        ApiRoutes.RegisterCrmProducts(app);
        ApiRoutes.RegisterCrmQuotes(app);
        ApiRoutes.RegisterCrmCalls(app);
        ApiRoutes.RegisterCrmEmails(app);
        ApiRoutes.RegisterCrmMeetings(app);
        ApiRoutes.RegisterCrmNotes(app);
        ApiRoutes.RegisterCrmTasks(app);
        ApiRoutes.RegisterCrmCommunications(app);
        ApiRoutes.RegisterCrmPostalMail(app);
        ApiRoutes.RegisterCrmFeedbackSubmissions(app);

        ApiRoutes.RegisterCrmAppointments(app);
        ApiRoutes.RegisterCrmLeads(app);
        ApiRoutes.RegisterCrmUsers(app);

        ApiRoutes.RegisterCrmCarts(app);
        ApiRoutes.RegisterCrmOrders(app);
        ApiRoutes.RegisterCrmInvoices(app);
        ApiRoutes.RegisterCrmDiscounts(app);
        ApiRoutes.RegisterCrmFees(app);
        ApiRoutes.RegisterCrmTaxes(app);
        ApiRoutes.RegisterCrmCommercePayments(app);
        ApiRoutes.RegisterCrmCommerceSubscriptions(app);

        ApiRoutes.RegisterCrmListings(app);
        ApiRoutes.RegisterCrmContracts(app);
        ApiRoutes.RegisterCrmCourses(app);
        ApiRoutes.RegisterCrmServices(app);
        ApiRoutes.RegisterCrmDealSplits(app);
        ApiRoutes.RegisterDealSplitBatches(app);
        ApiRoutes.RegisterCrmGoalTargets(app);
        ApiRoutes.RegisterCrmPartnerClients(app);
        ApiRoutes.RegisterCrmPartnerServices(app);
        ApiRoutes.RegisterCrmTranscriptions(app);

        // Associations (before generic CRM catch-all)
        ApiRoutes.Associations.RegisterAssociationsV3(app);
        ApiRoutes.Associations.RegisterAssociationsV4(app);
        ApiRoutes.Associations.RegisterAssociationsV202509(app);
        ApiRoutes.Associations.RegisterAssociationsV202509AtKiotaPath(app);
        ApiRoutes.Associations.RegisterAssociationLabelWritesV202609(app);

        // V202509 & V202603/V202609 CRM Objects
        ApiRoutes.RegisterCrmObjectsV202509(app);
        ApiRoutes.RegisterCrmObjectsV202603AndV202609(app);

        // Generic CRM Objects catch-all (handles deals alias, 0-* aliases, and custom 2-* schemas)
        ApiRoutes.RegisterGenericCrmObjectsApi(app);

        // Metadata APIs
        ApiRoutes.Properties.RegisterPropertiesV3(app);
        ApiRoutes.Properties.RegisterPropertiesV202509(app);
        ApiRoutes.Properties.RegisterPropertiesV202509AtKiotaPath(app);
        ApiRoutes.Properties.RegisterPropertyValidationsV3(app);
        ApiRoutes.Properties.RegisterPropertyValidationRules(app);
        ApiRoutes.Pipelines.RegisterPipelinesV3(app);
        ApiRoutes.RegisterSchemasApi(app);

        // Owners, Marketing, Subscriptions, Webhooks, Lists, Files, Events, Conversations
        ApiRoutes.Owners.RegisterOwnersV3(app);
        ApiRoutes.Marketing.RegisterMarketingTransactionalApi(app);
        ApiRoutes.Marketing.RegisterMarketingEventsApi(app);
        ApiRoutes.Marketing.RegisterMarketingEmailsApi(app);
        ApiRoutes.Marketing.RegisterCampaignsApi(app);
        ApiRoutes.Marketing.RegisterSingleSendApi(app);
        ApiRoutes.Marketing.RegisterSingleSendV202603Api(app);

        ApiRoutes.Subscriptions.RegisterSubscriptionsV3Api(app);
        ApiRoutes.Subscriptions.RegisterSubscriptionsV3KiotaApi(app);
        ApiRoutes.Subscriptions.RegisterSubscriptionsV4Api(app);
        ApiRoutes.Subscriptions.RegisterSubscriptionsV4KiotaApi(app);

        ApiRoutes.Webhooks.RegisterWebhooksApi(app);
        ApiRoutes.RegisterCrmLists(app);
        ApiRoutes.RegisterFiles(app);
        ApiRoutes.RegisterEvents(app);
        ApiRoutes.RegisterConversationsApi(app);

        ApiRoutes.RegisterImportsApi(app);
        ApiRoutes.RegisterExportsApi(app);
        ApiRoutes.RegisterTimelineApi(app);
        ApiRoutes.RegisterCrmExtensions(app);

        ApiRoutes.Automation.RegisterAutomationActionsV4(app);
        ApiRoutes.Automation.RegisterAutomationSequencesV4(app);

        ApiRoutes.Account.RegisterAccountInfoV3Api(app);
        ApiRoutes.Account.RegisterAccountInfoV202509Api(app);
        ApiRoutes.Account.RegisterAccountInfoKiotaV202509Api(app);
        ApiRoutes.Account.RegisterAuditLogsV3Api(app);
        ApiRoutes.Multicurrency.RegisterMulticurrencyV3Api(app);
        ApiRoutes.UserProvisioning.RegisterUserProvisioningV3Api(app);
        ApiRoutes.TaxRates.RegisterTaxRatesV1Api(app);

        ApiRoutes.BusinessUnits.RegisterBusinessUnitsV3Api(app);
        ApiRoutes.Scheduler.RegisterSchedulerMeetingsV3Api(app);
        ApiRoutes.Scheduler.RegisterSchedulerMeetingsV3KiotaApi(app);

        ApiRoutes.CmsTags.RegisterCmsTagsV3Api(app);
        ApiRoutes.CmsBlogSettings.RegisterCmsBlogSettingsV3Api(app);
        ApiRoutes.RegisterCmsBlogPostsApi(app);
        ApiRoutes.RegisterCmsBlogAuthorsApi(app);

        ApiRoutes.RegisterCmsPagesApi(app);
        ApiRoutes.RegisterCmsPagesKiotaApi(app);
        ApiRoutes.RegisterCmsDomainsApi(app);
        ApiRoutes.RegisterCmsUrlRedirectsApi(app);
        ApiRoutes.RegisterCmsUrlMappingsApi(app);

        ApiRoutes.RegisterCmsHubDbApi(app);
        ApiRoutes.RegisterCmsSourceCodeApi(app);
        ApiRoutes.RegisterCmsSiteSearchApi(app);
        ApiRoutes.RegisterCmsContentAuditApi(app);
        ApiRoutes.RegisterCmsMediaBridgeApi(app);

        ApiRoutes.MetaOrigins.RegisterMetaOriginsV1Api(app);

        return app;
    }
}
