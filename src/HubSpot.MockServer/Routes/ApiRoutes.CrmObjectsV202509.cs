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
    internal static void RegisterCrmObjectsV202509(WebApplication app)
    {
        var group = app.MapGroup("/crm/objects/2025-09/{objectType}")
            .WithTags("CRM Objects V202509");

        group.MapGet("", GetObjectsV202509);
        group.MapPost("", CreateObjectV202509);
        group.MapGet("{objectId}", GetObjectByIdV202509);
        group.MapPatch("{objectId}", UpdateObjectV202509);
        group.MapDelete("{objectId}", DeleteObjectV202509);

        group.MapPost("batch/create", BatchCreateV202509);
        group.MapPost("batch/read", BatchReadV202509);
        group.MapPost("batch/update", BatchUpdateV202509);
        group.MapPost("batch/upsert", BatchUpsertV202509);
        group.MapPost("batch/archive", BatchArchiveV202509);

        group.MapPost("search", SearchObjectsV202509);
        group.MapPost("merge", MergeV202509);
        group.MapPost("gdpr-delete", GdprDeleteV202509);
    }

    private static IResult GetObjectsV202509(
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

    private static IResult CreateObjectV202509(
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
        return Results.Created($"/crm/objects/2025-09/{objectType}/{dto.Id}", dto);
    }

    private static IResult GetObjectByIdV202509(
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

        return Results.Ok(CrmRouteHelpers.ToSimplePublicObjectWithAssociations(record, associationsGraph, properties, associations));
    }

    private static IResult UpdateObjectV202509(
        HttpContext context,
        string objectType,
        string objectId,
        [FromBody] SimplePublicObjectInput input,
        CommandBus commandBus,
        AssociationGraph associationsGraph)
    {
        var result = commandBus.UpdateRecord(
            objectType,
            objectId,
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

    private static IResult DeleteObjectV202509(
        HttpContext context,
        string objectType,
        string objectId,
        CommandBus commandBus)
    {
        var result = commandBus.ArchiveRecord(objectType, objectId, ChangeAttribution.FromHttpContext(context));
        return result.NotFound ? Results.NotFound() : Results.NoContent();
    }

    private static IResult BatchCreateV202509(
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

    private static IResult BatchReadV202509(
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

    private static IResult BatchUpdateV202509(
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

    private static IResult BatchUpsertV202509(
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

    private static IResult BatchArchiveV202509(
        HttpContext context,
        string objectType,
        [FromBody] BatchInputSimplePublicObjectId input,
        CommandBus commandBus)
    {
        var attribution = ChangeAttribution.FromHttpContext(context);
        foreach (var item in input.Inputs)
        {
            commandBus.ArchiveRecord(objectType, item.Id, attribution);
        }

        return Results.NoContent();
    }

    private static IResult SearchObjectsV202509(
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

    private static IResult MergeV202509(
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
        return Results.Ok(CrmRouteHelpers.ToSimplePublicObjectWithAssociations(result.Value!, associationsGraph));
    }

    private static IResult GdprDeleteV202509(
        HttpContext context,
        string objectType,
        [FromBody] PublicGdprDeleteInput input,
        CommandBus commandBus)
    {
        var result = commandBus.ArchiveRecord(objectType, input.ObjectId, ChangeAttribution.FromHttpContext(context));
        return result.NotFound ? Results.NotFound() : Results.NoContent();
    }

    internal static IResult? EnsureObjectTypeKnown(ObjectTypeRegistry registry, string objectType)
    {
        if (registry.GetObjectType(objectType) is not null)
        {
            return null;
        }

        var check = registry.ValidateWrite(objectType, new Dictionary<string, string?>(), isCreate: false);
        return check.IsValid ? null : CrmRouteHelpers.ToErrorResult(check);
    }
}
