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
    internal static void RegisterStandardCrmObject(
        WebApplication app,
        string route,
        string tag,
        string idParameterName)
    {
        var group = app.MapGroup($"/crm/v3/objects/{route}")
            .WithTags(tag);

        // GET /crm/v3/objects/{objectType}
        group.MapGet("", (
            ObjectTypeRegistry registry,
            CrmRecordStore store,
            AssociationGraph associationsGraph,
            int limit = 10,
            string? after = null,
            bool archived = false,
            string[]? properties = null,
            string[]? propertiesWithHistory = null,
            string[]? associations = null) =>
        {
            var canonicalTypeId = registry.ResolveOrFallback(route);
            var (items, nextAfter) = store.List(canonicalTypeId, limit, after, archived);

            var results = items
                .Select(r => CrmRouteHelpers.ToSimplePublicObject(r, associationsGraph, properties, propertiesWithHistory, associations))
                .ToList();

            var response = new CollectionResponseSimplePublicObject
            {
                Results = results,
                Paging = nextAfter is not null ? new Paging { Next = new NextPage { After = nextAfter } } : null
            };

            return Results.Ok(response);
        });

        // GET /crm/v3/objects/{objectType}/{objectId}
        group.MapGet($"/{{{idParameterName}}}", (
            HttpContext context,
            ObjectTypeRegistry registry,
            CrmRecordStore store,
            AssociationGraph associationsGraph,
            string[]? properties = null,
            string[]? propertiesWithHistory = null,
            string[]? associations = null,
            bool archived = false,
            string? idProperty = null) =>
        {
            var objectId = context.Request.RouteValues[idParameterName]?.ToString();
            if (string.IsNullOrEmpty(objectId))
            {
                return Results.BadRequest();
            }

            var canonicalTypeId = registry.ResolveOrFallback(route);
            var record = !string.IsNullOrWhiteSpace(idProperty) && !string.Equals(idProperty, "hs_object_id", StringComparison.OrdinalIgnoreCase)
                ? store.FindByProperty(canonicalTypeId, idProperty, objectId, archived)
                : store.TryGet(canonicalTypeId, objectId, archived);

            if (record is null || record.Archived != archived)
            {
                return Results.NotFound();
            }

            return Results.Ok(CrmRouteHelpers.ToSimplePublicObject(record, associationsGraph, properties, propertiesWithHistory, associations));
        });

        // POST /crm/v3/objects/{objectType}
        group.MapPost("", (
            HttpContext context,
            [FromBody] SimplePublicObjectInputForCreate inputForCreate,
            CommandBus commandBus,
            AssociationGraph associationsGraph) =>
        {
            var attribution = ChangeAttribution.FromHttpContext(context);
            var inlineAssocs = CrmRouteHelpers.ParseInlineAssociations(inputForCreate.Associations);
            var result = commandBus.CreateRecord(
                route,
                CrmRouteHelpers.ToNullableDictionary(inputForCreate.Properties),
                inlineAssocs,
                attribution);

            if (!result.IsSuccess)
            {
                return result.ValidationError is not null
                    ? CrmRouteHelpers.ToErrorResult(result.ValidationError)
                    : Results.BadRequest();
            }

            var dto = CrmRouteHelpers.ToSimplePublicObject(result.Value!, associationsGraph);
            return Results.Created($"/crm/v3/objects/{route}/{dto.Id}", dto);
        });

        // PATCH /crm/v3/objects/{objectType}/{objectId}
        group.MapPatch($"/{{{idParameterName}}}", (
            HttpContext context,
            [FromBody] SimplePublicObjectInput inputForUpdate,
            ObjectTypeRegistry registry,
            CrmRecordStore store,
            CommandBus commandBus,
            AssociationGraph associationsGraph,
            string? idProperty = null) =>
        {
            var objectId = context.Request.RouteValues[idParameterName]?.ToString();
            if (string.IsNullOrEmpty(objectId))
            {
                return Results.BadRequest();
            }

            var canonicalTypeId = registry.ResolveOrFallback(route);
            var resolvedId = objectId;
            if (!string.IsNullOrWhiteSpace(idProperty) && !string.Equals(idProperty, "hs_object_id", StringComparison.OrdinalIgnoreCase))
            {
                var found = store.FindByProperty(canonicalTypeId, idProperty, objectId);
                if (found is null) return Results.NotFound();
                resolvedId = found.Id;
            }

            var attribution = ChangeAttribution.FromHttpContext(context);
            var result = commandBus.UpdateRecord(
                canonicalTypeId,
                resolvedId,
                CrmRouteHelpers.ToNullableDictionary(inputForUpdate.Properties),
                attribution);

            if (result.NotFound) return Results.NotFound();
            if (!result.IsSuccess)
            {
                return result.ValidationError is not null
                    ? CrmRouteHelpers.ToErrorResult(result.ValidationError)
                    : Results.BadRequest();
            }

            return Results.Ok(CrmRouteHelpers.ToSimplePublicObject(result.Value!, associationsGraph));
        });

        // DELETE /crm/v3/objects/{objectType}/{objectId}
        group.MapDelete($"/{{{idParameterName}}}", (
            HttpContext context,
            CommandBus commandBus) =>
        {
            var objectId = context.Request.RouteValues[idParameterName]?.ToString();
            if (string.IsNullOrEmpty(objectId))
            {
                return Results.BadRequest();
            }

            var result = commandBus.ArchiveRecord(route, objectId, ChangeAttribution.FromHttpContext(context));
            return result.NotFound ? Results.NotFound() : Results.NoContent();
        });

        // POST /crm/v3/objects/{objectType}/search
        group.MapPost("/search", (
            [FromBody] PublicObjectSearchRequest request,
            ObjectTypeRegistry registry,
            CrmRecordStore store,
            FilterCompiler compiler,
            AssociationGraph associationsGraph) =>
        {
            var canonicalTypeId = registry.ResolveOrFallback(route);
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

            var response = new CollectionResponseWithTotalSimplePublicObjectWithAssociations
            {
                Results = results,
                Total = execution.Total,
                Paging = execution.NextAfter is not null ? new Paging { Next = new NextPage { After = execution.NextAfter } } : null
            };

            return Results.Ok(response);
        });

        // POST /crm/v3/objects/{objectType}/merge
        group.MapPost("/merge", (
            HttpContext context,
            [FromBody] PublicMergeInput input,
            CommandBus commandBus,
            AssociationGraph associationsGraph) =>
        {
            var result = commandBus.MergeRecords(
                route,
                input.PrimaryObjectId,
                input.ObjectIdToMerge,
                ChangeAttribution.FromHttpContext(context));

            if (result.ValidationError is not null)
            {
                return CrmRouteHelpers.ToErrorResult(result.ValidationError);
            }

            if (result.NotFound || !result.IsSuccess)
            {
                return Results.NotFound();
            }

            return Results.Ok(CrmRouteHelpers.ToSimplePublicObject(result.Value!, associationsGraph));
        });

        // POST /crm/v3/objects/{objectType}/gdpr-delete
        group.MapPost("/gdpr-delete", (
            HttpContext context,
            [FromBody] PublicGdprDeleteInput input,
            CommandBus commandBus) =>
        {
            var result = commandBus.ArchiveRecord(route, input.ObjectId, ChangeAttribution.FromHttpContext(context));
            return result.NotFound ? Results.NotFound() : Results.NoContent();
        });

        RegisterStandardCrmObjectBatchOperations(app, route, tag);
    }
}
