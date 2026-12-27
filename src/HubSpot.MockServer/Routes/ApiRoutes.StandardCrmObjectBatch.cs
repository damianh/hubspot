using DamianH.HubSpot.MockServer.Apis.Models;
using DamianH.HubSpot.MockServer.Commands;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DamianH.HubSpot.MockServer.Routes;

internal static partial class ApiRoutes
{
    internal static void RegisterStandardCrmObjectBatchOperations(
        WebApplication app,
        string route,
        string tag)
    {
        var batchGroup = app.MapGroup($"/crm/v3/objects/{route}/batch")
            .WithTags(tag);

        batchGroup.MapPost("/create", (
            HttpContext context,
            [FromBody] BatchInputSimplePublicObjectInputForCreate batchInput,
            CommandBus commandBus,
            AssociationGraph associationsGraph,
            TimeProvider timeProvider) =>
        {
            if (batchInput?.Inputs == null || batchInput.Inputs.Count == 0)
            {
                return Results.BadRequest(new { message = "Invalid request body" });
            }

            var attribution = ChangeAttribution.FromHttpContext(context);
            var results = new List<SimplePublicObject>();
            var started = timeProvider.GetUtcNow().UtcDateTime;

            foreach (var input in batchInput.Inputs)
            {
                var inlineAssocs = CrmRouteHelpers.ParseInlineAssociations(input.Associations);
                var created = commandBus.CreateRecord(
                    route,
                    CrmRouteHelpers.ToNullableDictionary(input.Properties),
                    inlineAssocs,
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
                Status = "COMPLETE",
                StartedAt = started,
                CompletedAt = timeProvider.GetUtcNow().UtcDateTime,
                Results = results
            });
        });

        batchGroup.MapPost("/read", (
            [FromBody] BatchReadInputSimplePublicObjectId batchInput,
            ObjectTypeRegistry registry,
            CrmRecordStore store,
            AssociationGraph associationsGraph,
            TimeProvider timeProvider,
            [FromQuery] string[]? properties = null) =>
        {
            if (batchInput?.Inputs == null || batchInput.Inputs.Count == 0)
            {
                return Results.BadRequest(new { message = "Invalid request body" });
            }

            var canonicalTypeId = registry.ResolveOrFallback(route);
            var effectiveProps = properties is { Length: > 0 } ? properties : batchInput.Properties?.ToArray();
            var historyProps = batchInput.PropertiesWithHistory?.ToArray();
            var useIdProperty = !string.IsNullOrWhiteSpace(batchInput.IdProperty) &&
                                !string.Equals(batchInput.IdProperty, "hs_object_id", StringComparison.OrdinalIgnoreCase);
            var started = timeProvider.GetUtcNow().UtcDateTime;
            var results = new List<SimplePublicObject>();

            foreach (var input in batchInput.Inputs)
            {
                var record = useIdProperty
                    ? store.FindByProperty(canonicalTypeId, batchInput.IdProperty!, input.Id, includeArchived: false)
                    : store.TryGet(canonicalTypeId, input.Id, includeArchived: false);
                if (record is not null)
                {
                    results.Add(CrmRouteHelpers.ToSimplePublicObject(record, associationsGraph, effectiveProps, historyProps));
                }
            }

            return Results.Ok(new BatchResponseSimplePublicObject
            {
                Status = "COMPLETE",
                StartedAt = started,
                CompletedAt = timeProvider.GetUtcNow().UtcDateTime,
                Results = results
            });
        });

        batchGroup.MapPost("/update", (
            HttpContext context,
            [FromBody] BatchInputSimplePublicObjectBatchInput batchInput,
            CommandBus commandBus,
            AssociationGraph associationsGraph,
            TimeProvider timeProvider) =>
        {
            if (batchInput?.Inputs == null || batchInput.Inputs.Count == 0)
            {
                return Results.BadRequest(new { message = "Invalid request body" });
            }

            var attribution = ChangeAttribution.FromHttpContext(context);
            var started = timeProvider.GetUtcNow().UtcDateTime;
            var results = new List<SimplePublicObject>();

            foreach (var input in batchInput.Inputs)
            {
                var updated = commandBus.UpdateRecord(
                    route,
                    input.Id,
                    CrmRouteHelpers.ToNullableDictionary(input.Properties),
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
                Status = "COMPLETE",
                StartedAt = started,
                CompletedAt = timeProvider.GetUtcNow().UtcDateTime,
                Results = results
            });
        });

        batchGroup.MapPost("/archive", (
            HttpContext context,
            [FromBody] BatchInputSimplePublicObjectId batchInput,
            CommandBus commandBus) =>
        {
            if (batchInput?.Inputs == null || batchInput.Inputs.Count == 0)
            {
                return Results.BadRequest(new { message = "Invalid request body" });
            }

            var attribution = ChangeAttribution.FromHttpContext(context);
            foreach (var input in batchInput.Inputs)
            {
                commandBus.ArchiveRecord(route, input.Id, attribution);
            }

            return Results.NoContent();
        });

        batchGroup.MapPost("/upsert", (
            HttpContext context,
            [FromBody] BatchInputSimplePublicObjectBatchInputUpsert batchInput,
            CommandBus commandBus,
            AssociationGraph associationsGraph,
            TimeProvider timeProvider) =>
        {
            if (batchInput?.Inputs == null || batchInput.Inputs.Count == 0)
            {
                return Results.BadRequest(new { message = "Invalid request body" });
            }

            var attribution = ChangeAttribution.FromHttpContext(context);
            var started = timeProvider.GetUtcNow().UtcDateTime;
            var results = new List<SimplePublicObject>();

            foreach (var input in batchInput.Inputs)
            {
                var upserted = commandBus.UpsertRecord(
                    route,
                    input.Id,
                    input.IdProperty,
                    CrmRouteHelpers.ToNullableDictionary(input.Properties),
                    attribution);

                if (!upserted.IsSuccess)
                {
                    return upserted.ValidationError is not null
                        ? CrmRouteHelpers.ToErrorResult(upserted.ValidationError)
                        : Results.BadRequest();
                }

                results.Add(CrmRouteHelpers.ToSimplePublicObject(upserted.Value!, associationsGraph));
            }

            return Results.Ok(new BatchResponseSimplePublicUpsertObject
            {
                Status = "COMPLETE",
                Results = results
            });
        });
    }
}
