using DamianH.HubSpot.MockServer.Engines;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Repositories.List;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DamianH.HubSpot.MockServer.Routes;

internal static partial class ApiRoutes
{
    internal static void RegisterCrmLists(WebApplication app)
    {
        var lists = app.MapGroup("/crm/v3/lists");

        lists.MapGet("/", (
            ListRepository repo) =>
        {
            var allLists = repo.GetAllLists();
            return Results.Ok(new
            {
                lists = allLists.Select(l => new
                {
                    listId = l.Id,
                    name = l.Name,
                    objectTypeId = l.ObjectTypeId,
                    processingType = l.ProcessingType,
                    size = l.Id is not null ? repo.GetMemberships(l.Id).Count() : 0,
                    createdAt = l.CreatedAt,
                    updatedAt = l.UpdatedAt,
                    filterBranch = l.FilterBranch
                })
            });
        });

        lists.MapPost("/", (
            [FromBody] System.Text.Json.JsonElement request,
            ListRepository repo,
            DynamicListEngine dynamicListEngine) =>
        {
            var list = new ListDefinition
            {
                Name = request.GetProperty("name").GetString(),
                ObjectTypeId = request.TryGetProperty("objectTypeId", out var oti) ? oti.GetString() : "0-1",
                ProcessingType = request.TryGetProperty("processingType", out var pt) ? pt.GetString() : "MANUAL",
                FilterBranch = request.TryGetProperty("filterBranch", out var fb) && fb.ValueKind != System.Text.Json.JsonValueKind.Null
                    ? fb.Clone()
                    : null
            };

            if (string.Equals(list.ProcessingType, "DYNAMIC", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    dynamicListEngine.ValidateFilterBranch(list);
                }
                catch (FilterValidationException ex)
                {
                    return CrmRouteHelpers.ToErrorResult(WriteValidationResult.InvalidRequest(ex.Message));
                }
            }

            var created = repo.CreateList(list);
            if (created.Id is not null && string.Equals(created.ProcessingType, "DYNAMIC", StringComparison.OrdinalIgnoreCase))
            {
                dynamicListEngine.EvaluateList(created.Id);
            }

            return Results.Ok(new
            {
                listId = created.Id,
                name = created.Name,
                objectTypeId = created.ObjectTypeId,
                processingType = created.ProcessingType,
                createdAt = created.CreatedAt,
                updatedAt = created.UpdatedAt,
                filterBranch = created.FilterBranch
            });
        });

        lists.MapGet("/{listId}", (
            string listId,
            ListRepository repo) =>
        {
            var list = repo.GetList(listId);
            if (list == null)
            {
                return Results.NotFound();
            }

            return Results.Ok(new
            {
                listId = list.Id,
                name = list.Name,
                objectTypeId = list.ObjectTypeId,
                processingType = list.ProcessingType,
                createdAt = list.CreatedAt,
                updatedAt = list.UpdatedAt,
                filterBranch = list.FilterBranch
            });
        });

        lists.MapPatch("/{listId}", (
            string listId,
            [FromBody] System.Text.Json.JsonElement request,
            ListRepository repo,
            DynamicListEngine dynamicListEngine) =>
        {
            var updates = new ListDefinition
            {
                Name = request.TryGetProperty("name", out var name) ? name.GetString() : null,
                FilterBranch = request.TryGetProperty("filterBranch", out var fb) && fb.ValueKind != System.Text.Json.JsonValueKind.Null
                    ? fb.Clone()
                    : null
            };

            var existing = repo.GetList(listId);
            if (existing == null)
            {
                return Results.NotFound();
            }

            if (updates.FilterBranch is not null &&
                string.Equals(existing.ProcessingType, "DYNAMIC", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    dynamicListEngine.ValidateFilterBranch(new ListDefinition
                    {
                        ObjectTypeId = existing.ObjectTypeId,
                        ProcessingType = existing.ProcessingType,
                        FilterBranch = updates.FilterBranch
                    });
                }
                catch (FilterValidationException ex)
                {
                    return CrmRouteHelpers.ToErrorResult(WriteValidationResult.InvalidRequest(ex.Message));
                }
            }

            var updated = repo.UpdateList(listId, updates);
            if (updated == null)
            {
                return Results.NotFound();
            }

            if (updated.Id is not null && string.Equals(updated.ProcessingType, "DYNAMIC", StringComparison.OrdinalIgnoreCase))
            {
                dynamicListEngine.EvaluateList(updated.Id);
            }

            return Results.Ok(new
            {
                listId = updated.Id,
                name = updated.Name,
                objectTypeId = updated.ObjectTypeId,
                processingType = updated.ProcessingType,
                createdAt = updated.CreatedAt,
                updatedAt = updated.UpdatedAt,
                filterBranch = updated.FilterBranch
            });
        });

        lists.MapDelete("/{listId}", (
            string listId,
            ListRepository repo) =>
        {
            var deleted = repo.DeleteList(listId);
            return deleted ? Results.NoContent() : Results.NotFound();
        });

        lists.MapPut("/{listId}/memberships/add", (
            string listId,
            [FromBody] System.Text.Json.JsonElement request,
            ListRepository repo) =>
        {
            List<string> recordIds = [];
            foreach (var id in request.GetProperty("recordIds").EnumerateArray())
            {
                recordIds.Add(id.GetString()!);
            }

            repo.AddMemberships(listId, recordIds);
            return Results.Ok();
        });

        lists.MapPut("/{listId}/memberships/remove", (
            string listId,
            [FromBody] System.Text.Json.JsonElement request,
            ListRepository repo) =>
        {
            List<string> recordIds = [];
            foreach (var id in request.GetProperty("recordIds").EnumerateArray())
            {
                recordIds.Add(id.GetString()!);
            }

            repo.RemoveMemberships(listId, recordIds);
            return Results.Ok();
        });

        lists.MapGet("/{listId}/memberships", (
            string listId,
            ListRepository repo) =>
        {
            var members = repo.GetMemberships(listId);
            return Results.Ok(new { results = members });
        });
    }
}
