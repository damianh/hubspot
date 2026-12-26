using DamianH.HubSpot.MockServer.Apis.Models;
using DamianH.HubSpot.MockServer.Commands;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DamianH.HubSpot.MockServer.Routes;

internal static partial class ApiRoutes
{
    internal static void RegisterCrmCompanies(WebApplication app) => RegisterStandardCrmObject(app, "companies", "Companies", "companyId");
    internal static void RegisterCrmContacts(WebApplication app) => RegisterStandardCrmObject(app, "contacts", "Contacts", "contactId");
    internal static void RegisterCrmDeals(WebApplication app) => RegisterStandardCrmObject(app, "0-3", "Deals", "dealId");
    internal static void RegisterCrmLineItems(WebApplication app) => RegisterStandardCrmObject(app, "line_items", "LineItems", "lineItemId");
    internal static void RegisterCrmTickets(WebApplication app) => RegisterStandardCrmObject(app, "tickets", "Tickets", "ticketId");
    internal static void RegisterCrmProducts(WebApplication app) => RegisterStandardCrmObject(app, "products", "Products", "productId");
    internal static void RegisterCrmQuotes(WebApplication app) => RegisterStandardCrmObject(app, "quotes", "Quotes", "quoteId");
    internal static void RegisterCrmCalls(WebApplication app) => RegisterStandardCrmObject(app, "calls", "Calls", "callId");
    internal static void RegisterCrmEmails(WebApplication app) => RegisterStandardCrmObject(app, "emails", "Emails", "emailId");
    internal static void RegisterCrmMeetings(WebApplication app) => RegisterStandardCrmObject(app, "meetings", "Meetings", "meetingId");
    internal static void RegisterCrmNotes(WebApplication app) => RegisterStandardCrmObject(app, "notes", "Notes", "noteId");
    internal static void RegisterCrmTasks(WebApplication app) => RegisterStandardCrmObject(app, "tasks", "Tasks", "taskId");
    internal static void RegisterCrmCommunications(WebApplication app) => RegisterStandardCrmObject(app, "communications", "Communications", "communicationId");
    internal static void RegisterCrmPostalMail(WebApplication app) => RegisterStandardCrmObject(app, "postal_mail", "PostalMail", "postalMailId");
    internal static void RegisterCrmFeedbackSubmissions(WebApplication app) => RegisterStandardCrmObject(app, "feedback_submissions", "FeedbackSubmissions", "feedbackSubmissionId");
    internal static void RegisterCrmGoals(WebApplication app) => RegisterStandardCrmObject(app, "goal_targets", "Goals", "goalId");

    internal static void RegisterCrmAppointments(WebApplication app) => RegisterStandardCrmObject(app, "appointments", "Appointments", "appointmentId");
    internal static void RegisterCrmLeads(WebApplication app) => RegisterStandardCrmObject(app, "leads", "Leads", "leadId");
    internal static void RegisterCrmUsers(WebApplication app) => RegisterStandardCrmObject(app, "users", "Users", "userId");

    internal static void RegisterCrmCarts(WebApplication app) => RegisterStandardCrmObject(app, "carts", "Carts", "cartId");
    internal static void RegisterCrmOrders(WebApplication app) => RegisterStandardCrmObject(app, "orders", "Orders", "orderId");
    internal static void RegisterCrmInvoices(WebApplication app) => RegisterStandardCrmObject(app, "invoices", "Invoices", "invoiceId");
    internal static void RegisterCrmDiscounts(WebApplication app) => RegisterStandardCrmObject(app, "discounts", "Discounts", "discountId");
    internal static void RegisterCrmFees(WebApplication app) => RegisterStandardCrmObject(app, "fees", "Fees", "feeId");
    internal static void RegisterCrmTaxes(WebApplication app) => RegisterStandardCrmObject(app, "taxes", "Taxes", "taxId");
    internal static void RegisterCrmCommercePayments(WebApplication app) => RegisterStandardCrmObject(app, "commerce_payments", "CommercePayments", "commercePaymentId");
    internal static void RegisterCrmCommerceSubscriptions(WebApplication app) => RegisterStandardCrmObject(app, "commerce_subscriptions", "CommerceSubscriptions", "commerceSubscriptionId");

    internal static void RegisterCrmListings(WebApplication app) => RegisterStandardCrmObject(app, "listings", "Listings", "listingId");
    internal static void RegisterCrmContracts(WebApplication app) => RegisterStandardCrmObject(app, "contracts", "Contracts", "contractId");
    internal static void RegisterCrmCourses(WebApplication app) => RegisterStandardCrmObject(app, "courses", "Courses", "courseId");
    internal static void RegisterCrmServices(WebApplication app) => RegisterStandardCrmObject(app, "services", "Services", "serviceId");
    internal static void RegisterCrmDealSplits(WebApplication app) => RegisterStandardCrmObject(app, "deal_splits", "DealSplits", "dealSplitId");
    internal static void RegisterCrmGoalTargets(WebApplication app) => RegisterStandardCrmObject(app, "goal_targets", "GoalTargets", "goalTargetId");
    internal static void RegisterCrmPartnerClients(WebApplication app) => RegisterStandardCrmObject(app, "partner_clients", "PartnerClients", "partnerClientId");
    internal static void RegisterCrmPartnerServices(WebApplication app) => RegisterStandardCrmObject(app, "partner_services", "PartnerServices", "partnerServiceId");
    internal static void RegisterCrmTranscriptions(WebApplication app) => RegisterStandardCrmObject(app, "transcriptions", "Transcriptions", "transcriptionId");

    internal static void RegisterGenericCrmObjectsApi(WebApplication app)
    {
        var group = app.MapGroup("/crm/v3/objects/{objectType}")
            .WithTags("Generic CRM Objects");

        group.MapGet("", GetGenericObjects);
        group.MapPost("", CreateGenericObject);
        group.MapGet("{objectId}", GetGenericObjectById);
        group.MapPatch("{objectId}", UpdateGenericObject);
        group.MapDelete("{objectId}", DeleteGenericObject);

        group.MapPost("batch/create", BatchCreateGeneric);
        group.MapPost("batch/read", BatchReadGeneric);
        group.MapPost("batch/update", BatchUpdateGeneric);
        group.MapPost("batch/upsert", BatchUpsertGeneric);
        group.MapPost("batch/archive", BatchArchiveGeneric);

        group.MapPost("search", SearchGenericObjects);
        group.MapPost("merge", MergeGenericObjects);
        group.MapPost("gdpr-delete", GdprDeleteGenericObject);
    }

    private static IResult GetGenericObjects(
        string objectType,
        ObjectTypeRegistry registry,
        CrmRecordStore store,
        AssociationGraph associationsGraph,
        int limit = 10,
        string? after = null,
        bool archived = false,
        string[]? properties = null,
        string[]? propertiesWithHistory = null,
        string[]? associations = null)
    {
        var typeError = EnsureObjectTypeKnown(registry, objectType);
        if (typeError is not null) return typeError;

        var canonicalTypeId = registry.ResolveOrFallback(objectType);
        var (items, nextAfter) = store.List(canonicalTypeId, limit, after, archived);

        var results = items
            .Select(r => CrmRouteHelpers.ToSimplePublicObjectWithAssociations(r, associationsGraph, properties, associations))
            .ToList();

        return Results.Ok(new CollectionResponseSimplePublicObjectWithAssociations
        {
            Results = results,
            Paging = nextAfter is not null ? new Paging { Next = new NextPage { After = nextAfter } } : null
        });
    }

    private static IResult CreateGenericObject(
        HttpContext context,
        string objectType,
        [FromBody] SimplePublicObjectInputForCreate input,
        CommandBus commandBus,
        AssociationGraph associationsGraph)
    {
        var result = commandBus.CreateRecord(
            objectType,
            CrmRouteHelpers.ToNullableDictionary(input.Properties),
            CrmRouteHelpers.ParseInlineAssociations(input.Associations),
            ChangeAttribution.FromHttpContext(context));

        if (!result.IsSuccess)
        {
            return result.ValidationError is not null
                ? CrmRouteHelpers.ToErrorResult(result.ValidationError)
                : Results.BadRequest();
        }

        var dto = CrmRouteHelpers.ToSimplePublicObject(result.Value!, associationsGraph);
        return Results.Created($"/crm/v3/objects/{objectType}/{dto.Id}", dto);
    }

    private static IResult GetGenericObjectById(
        string objectType,
        string objectId,
        ObjectTypeRegistry registry,
        CrmRecordStore store,
        AssociationGraph associationsGraph,
        string[]? properties = null,
        string[]? propertiesWithHistory = null,
        string[]? associations = null,
        bool archived = false,
        string? idProperty = null)
    {
        var typeError = EnsureObjectTypeKnown(registry, objectType);
        if (typeError is not null) return typeError;

        var canonicalTypeId = registry.ResolveOrFallback(objectType);
        var record = !string.IsNullOrWhiteSpace(idProperty) && !string.Equals(idProperty, "hs_object_id", StringComparison.OrdinalIgnoreCase)
            ? store.FindByProperty(canonicalTypeId, idProperty, objectId, archived)
            : store.TryGet(canonicalTypeId, objectId, archived);

        if (record is null || record.Archived != archived)
        {
            return Results.NotFound();
        }

        return Results.Ok(CrmRouteHelpers.ToSimplePublicObject(record, associationsGraph, properties, propertiesWithHistory, associations));
    }

    private static IResult UpdateGenericObject(
        HttpContext context,
        string objectType,
        string objectId,
        [FromBody] SimplePublicObjectInput input,
        ObjectTypeRegistry registry,
        CrmRecordStore store,
        CommandBus commandBus,
        AssociationGraph associationsGraph,
        string? idProperty = null)
    {
        var typeError = EnsureObjectTypeKnown(registry, objectType);
        if (typeError is not null) return typeError;

        var canonicalTypeId = registry.ResolveOrFallback(objectType);
        var resolvedId = objectId;
        if (!string.IsNullOrWhiteSpace(idProperty) && !string.Equals(idProperty, "hs_object_id", StringComparison.OrdinalIgnoreCase))
        {
            var found = store.FindByProperty(canonicalTypeId, idProperty, objectId);
            if (found is null) return Results.NotFound();
            resolvedId = found.Id;
        }

        var result = commandBus.UpdateRecord(
            canonicalTypeId,
            resolvedId,
            CrmRouteHelpers.ToNullableDictionary(input.Properties),
            ChangeAttribution.FromHttpContext(context));

        if (result.NotFound) return Results.NotFound();
        if (!result.IsSuccess)
        {
            return result.ValidationError is not null
                ? CrmRouteHelpers.ToErrorResult(result.ValidationError)
                : Results.BadRequest();
        }

        return Results.Ok(CrmRouteHelpers.ToSimplePublicObject(result.Value!, associationsGraph));
    }

    private static IResult DeleteGenericObject(
        HttpContext context,
        string objectType,
        string objectId,
        ObjectTypeRegistry registry,
        CommandBus commandBus)
    {
        var typeError = EnsureObjectTypeKnown(registry, objectType);
        if (typeError is not null) return typeError;

        var result = commandBus.ArchiveRecord(objectType, objectId, ChangeAttribution.FromHttpContext(context));
        return result.NotFound ? Results.NotFound() : Results.NoContent();
    }

    private static IResult BatchCreateGeneric(
        HttpContext context,
        string objectType,
        [FromBody] BatchInputSimplePublicObjectInputForCreate input,
        CommandBus commandBus,
        AssociationGraph associationsGraph,
        TimeProvider timeProvider)
    {
        var attribution = ChangeAttribution.FromHttpContext(context);
        var started = timeProvider.GetUtcNow().UtcDateTime;
        var results = new List<SimplePublicObject>();

        foreach (var item in input.Inputs)
        {
            var created = commandBus.CreateRecord(
                objectType,
                CrmRouteHelpers.ToNullableDictionary(item.Properties),
                CrmRouteHelpers.ParseInlineAssociations(item.Associations),
                attribution);

            if (!created.IsSuccess)
            {
                return created.ValidationError is not null
                    ? CrmRouteHelpers.ToErrorResult(created.ValidationError)
                    : Results.BadRequest();
            }

            results.Add(CrmRouteHelpers.ToSimplePublicObject(created.Value!, associationsGraph));
        }

        return Results.Ok(new BatchResponseSimplePublicObject
        {
            CompletedAt = timeProvider.GetUtcNow().UtcDateTime,
            StartedAt = started,
            Status = "COMPLETE",
            Results = results
        });
    }

    private static IResult BatchReadGeneric(
        string objectType,
        [FromBody] BatchReadInputSimplePublicObjectId input,
        ObjectTypeRegistry registry,
        CrmRecordStore store,
        AssociationGraph associationsGraph,
        TimeProvider timeProvider)
    {
        var typeError = EnsureObjectTypeKnown(registry, objectType);
        if (typeError is not null) return typeError;

        var canonicalTypeId = registry.ResolveOrFallback(objectType);
        var useIdProperty = !string.IsNullOrWhiteSpace(input.IdProperty) &&
                            !string.Equals(input.IdProperty, "hs_object_id", StringComparison.OrdinalIgnoreCase);
        var historyProps = input.PropertiesWithHistory?.ToArray();
        var started = timeProvider.GetUtcNow().UtcDateTime;
        var results = new List<SimplePublicObject>();

        foreach (var item in input.Inputs)
        {
            var record = useIdProperty
                ? store.FindByProperty(canonicalTypeId, input.IdProperty!, item.Id, includeArchived: false)
                : store.TryGet(canonicalTypeId, item.Id, includeArchived: false);
            if (record is not null)
            {
                results.Add(CrmRouteHelpers.ToSimplePublicObject(record, associationsGraph, input.Properties, historyProps));
            }
        }

        return Results.Ok(new BatchResponseSimplePublicObject
        {
            CompletedAt = timeProvider.GetUtcNow().UtcDateTime,
            StartedAt = started,
            Status = "COMPLETE",
            Results = results
        });
    }

    private static IResult BatchUpdateGeneric(
        HttpContext context,
        string objectType,
        [FromBody] BatchInputSimplePublicObjectBatchInput input,
        CommandBus commandBus,
        AssociationGraph associationsGraph,
        TimeProvider timeProvider)
    {
        var attribution = ChangeAttribution.FromHttpContext(context);
        var started = timeProvider.GetUtcNow().UtcDateTime;
        var results = new List<SimplePublicObject>();

        foreach (var item in input.Inputs)
        {
            var updated = commandBus.UpdateRecord(
                objectType,
                item.Id,
                CrmRouteHelpers.ToNullableDictionary(item.Properties),
                attribution);

            if (updated.NotFound) continue;
            if (!updated.IsSuccess)
            {
                return updated.ValidationError is not null
                    ? CrmRouteHelpers.ToErrorResult(updated.ValidationError)
                    : Results.BadRequest();
            }

            results.Add(CrmRouteHelpers.ToSimplePublicObject(updated.Value!, associationsGraph));
        }

        return Results.Ok(new BatchResponseSimplePublicObject
        {
            CompletedAt = timeProvider.GetUtcNow().UtcDateTime,
            StartedAt = started,
            Status = "COMPLETE",
            Results = results
        });
    }

    private static IResult BatchUpsertGeneric(
        HttpContext context,
        string objectType,
        [FromBody] BatchInputSimplePublicObjectBatchInputUpsert input,
        CommandBus commandBus,
        AssociationGraph associationsGraph,
        TimeProvider timeProvider)
    {
        var attribution = ChangeAttribution.FromHttpContext(context);
        var started = timeProvider.GetUtcNow().UtcDateTime;
        var results = new List<SimplePublicObject>();

        foreach (var item in input.Inputs)
        {
            var upserted = commandBus.UpsertRecord(
                objectType,
                item.Id,
                item.IdProperty,
                CrmRouteHelpers.ToNullableDictionary(item.Properties),
                attribution);

            if (!upserted.IsSuccess)
            {
                return upserted.ValidationError is not null
                    ? CrmRouteHelpers.ToErrorResult(upserted.ValidationError)
                    : Results.BadRequest();
            }

            results.Add(CrmRouteHelpers.ToSimplePublicObject(upserted.Value!, associationsGraph));
        }

        return Results.Ok(new BatchResponseSimplePublicObject
        {
            CompletedAt = timeProvider.GetUtcNow().UtcDateTime,
            StartedAt = started,
            Status = "COMPLETE",
            Results = results
        });
    }

    private static IResult BatchArchiveGeneric(
        HttpContext context,
        string objectType,
        [FromBody] BatchInputSimplePublicObjectId input,
        ObjectTypeRegistry registry,
        CommandBus commandBus)
    {
        var typeError = EnsureObjectTypeKnown(registry, objectType);
        if (typeError is not null) return typeError;

        var attribution = ChangeAttribution.FromHttpContext(context);
        foreach (var item in input.Inputs)
        {
            commandBus.ArchiveRecord(objectType, item.Id, attribution);
        }

        return Results.NoContent();
    }

    private static IResult SearchGenericObjects(
        string objectType,
        [FromBody] PublicObjectSearchRequest request,
        ObjectTypeRegistry registry,
        CrmRecordStore store,
        FilterCompiler compiler,
        AssociationGraph associationsGraph)
    {
        var typeError = EnsureObjectTypeKnown(registry, objectType);
        if (typeError is not null) return typeError;

        var canonicalTypeId = registry.ResolveOrFallback(objectType);
        var all = store.GetAll(canonicalTypeId, archived: false);
        SearchExecutionResult execution;
        try
        {
            execution = compiler.Execute(canonicalTypeId, all, CrmRouteHelpers.ToSearchQuerySpec(request));
        }
        catch (FilterValidationException ex)
        {
            return CrmRouteHelpers.ToErrorResult(WriteValidationResult.InvalidRequest(ex.Message));
        }

        var results = execution.Results
            .Select(r => CrmRouteHelpers.ToSimplePublicObjectWithAssociations(r, associationsGraph, request.Properties))
            .ToList();

        return Results.Ok(new CollectionResponseWithTotalSimplePublicObjectWithAssociations
        {
            Results = results,
            Total = execution.Total,
            Paging = execution.NextAfter is not null ? new Paging { Next = new NextPage { After = execution.NextAfter } } : null
        });
    }

    private static IResult MergeGenericObjects(
        HttpContext context,
        string objectType,
        [FromBody] PublicMergeInput input,
        CommandBus commandBus,
        AssociationGraph associationsGraph)
    {
        var result = commandBus.MergeRecords(
            objectType,
            input.PrimaryObjectId,
            input.ObjectIdToMerge,
            ChangeAttribution.FromHttpContext(context));

        if (result.ValidationError is not null) return CrmRouteHelpers.ToErrorResult(result.ValidationError);
        if (result.NotFound || !result.IsSuccess) return Results.NotFound();
        return Results.Ok(CrmRouteHelpers.ToSimplePublicObject(result.Value!, associationsGraph));
    }

    private static IResult GdprDeleteGenericObject(
        HttpContext context,
        string objectType,
        [FromBody] PublicGdprDeleteInput input,
        CommandBus commandBus)
    {
        var result = commandBus.ArchiveRecord(objectType, input.ObjectId, ChangeAttribution.FromHttpContext(context));
        return result.NotFound ? Results.NotFound() : Results.NoContent();
    }
}
