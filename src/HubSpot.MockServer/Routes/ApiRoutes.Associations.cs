using System.Globalization;
using System.Text.Json.Serialization;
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
    internal static class Associations
    {
        private static object[] FormatEdgeResults(IReadOnlyList<AssociationEdge> edges) =>
            edges
                .GroupBy(e => e.ToObjectId, StringComparer.Ordinal)
                .Select(object (g) => new
                {
                    toObjectId = g.Key,
                    associationTypes = g.Select(e => new
                    {
                        category = e.Category,
                        typeId = e.TypeId,
                        label = e.Label ?? e.TypeId.ToString(CultureInfo.InvariantCulture)
                    }).ToArray()
                })
                .ToArray();

        private static object FormatBatchReadResponse(
            Dictionary<string, IReadOnlyList<AssociationEdge>> batch,
            TimeProvider timeProvider) => new
            {
                status = "COMPLETE",
                results = batch.Select(kvp => new
                {
                    from = new { id = kvp.Key },
                    to = FormatEdgeResults(kvp.Value)
                }).ToArray(),
                startedAt = timeProvider.GetUtcNow().UtcDateTime,
                completedAt = timeProvider.GetUtcNow().UtcDateTime
            };

        internal static void RegisterAssociationsV3(WebApplication app)
        {
            var group = app.MapGroup("/crm/v3/associations")
                .WithTags("Associations V3");

            group.MapPost("/{fromObjectType}/{toObjectType}/batch/read", (
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromBody] BatchReadRequest request,
                AssociationGraph graph,
                TimeProvider timeProvider) =>
            {
                var results = graph.GetAssociationsBatch(request.Inputs.Select(i => i.Id), fromObjectType, toObjectType);
                return Results.Ok(FormatBatchReadResponse(results, timeProvider));
            });

            group.MapPost("/{fromObjectType}/{toObjectType}/batch/create", (
                HttpContext context,
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromBody] BatchCreateRequestV3? request,
                AssociationGraph graph,
                CommandBus commandBus,
                TimeProvider timeProvider) =>
            {
                if (request == null || request.Inputs == null || request.Inputs.Length == 0)
                {
                    return Results.BadRequest(new { error = "Request body is required and must contain inputs" });
                }

                var resolvedItems = new List<(AssociationInputV3 Item, int TypeId)>(request.Inputs.Length);
                foreach (var item in request.Inputs)
                {
                    var typeId = graph.ResolveTypeId(fromObjectType, toObjectType, item.Type);
                    if (!graph.TryValidateAssociationType(fromObjectType, toObjectType, typeId, null, out var error))
                    {
                        return CrmRouteHelpers.ToErrorResult(
                            WriteValidationResult.InvalidRequest(error ?? "Invalid association type."));
                    }

                    resolvedItems.Add((item, typeId));
                }

                var attribution = ChangeAttribution.FromHttpContext(context);
                var created = new List<AssociationEdge>(resolvedItems.Count);
                foreach (var (item, typeId) in resolvedItems)
                {
                    created.Add(commandBus.CreateAssociation(
                        fromObjectType, item.From.Id, toObjectType, item.To.Id, typeId, null, null, attribution));
                }

                return Results.Ok(new
                {
                    status = "COMPLETE",
                    results = created.Select(a => new
                    {
                        from = new { id = a.FromObjectId },
                        to = FormatEdgeResults([a])
                    }).ToArray(),
                    startedAt = timeProvider.GetUtcNow().UtcDateTime,
                    completedAt = timeProvider.GetUtcNow().UtcDateTime
                });
            });

            group.MapPost("/{fromObjectType}/{toObjectType}/batch/archive", (
                HttpContext context,
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromBody] BatchArchiveRequestV3 request,
                AssociationGraph graph,
                CommandBus commandBus) =>
            {
                var attribution = ChangeAttribution.FromHttpContext(context);
                foreach (var item in request.Inputs)
                {
                    var typeId = graph.ResolveTypeId(fromObjectType, toObjectType, item.Type);
                    commandBus.DeleteAssociation(fromObjectType, item.From.Id, toObjectType, item.To.Id, typeId, attribution);
                }

                return Results.NoContent();
            });

            group.MapGet("/{fromObjectType}/{fromObjectId}/{toObjectType}", (
                [FromRoute] string fromObjectType,
                [FromRoute] string fromObjectId,
                [FromRoute] string toObjectType,
                AssociationGraph graph) =>
            {
                var edges = graph.GetAssociations(fromObjectType, fromObjectId, toObjectType);
                return Results.Ok(new { results = FormatEdgeResults(edges), paging = (object?)null });
            });

            group.MapPut("/{fromObjectType}/{fromObjectId}/{toObjectType}/{toObjectId}", (
                HttpContext context,
                [FromRoute] string fromObjectType,
                [FromRoute] string fromObjectId,
                [FromRoute] string toObjectType,
                [FromRoute] string toObjectId,
                [FromBody] CreateAssociationRequest request,
                AssociationGraph graph,
                CommandBus commandBus) =>
            {
                var typeId = graph.ResolveTypeId(fromObjectType, toObjectType, request.AssociationTypeId);
                if (!graph.TryValidateAssociationType(fromObjectType, toObjectType, typeId, request.AssociationCategory, out var error))
                {
                    return CrmRouteHelpers.ToErrorResult(
                        WriteValidationResult.InvalidRequest(error ?? "Invalid association type."));
                }

                var edge = commandBus.CreateAssociation(
                    fromObjectType,
                    fromObjectId,
                    toObjectType,
                    toObjectId,
                    typeId,
                    request.AssociationCategory,
                    request.AssociationCategory == "USER_DEFINED" ? request.AssociationTypeId : null,
                    ChangeAttribution.FromHttpContext(context));

                return Results.Ok(new
                {
                    fromObjectTypeId = fromObjectType,
                    fromObjectId = edge.FromObjectId,
                    toObjectTypeId = toObjectType,
                    toObjectId = edge.ToObjectId,
                    labels = new[] { edge.Label }.Where(l => l != null).ToArray()
                });
            });

            group.MapDelete("/{fromObjectType}/{fromObjectId}/{toObjectType}/{toObjectId}", (
                HttpContext context,
                [FromRoute] string fromObjectType,
                [FromRoute] string fromObjectId,
                [FromRoute] string toObjectType,
                [FromRoute] string toObjectId,
                CommandBus commandBus) =>
            {
                commandBus.DeleteAssociation(fromObjectType, fromObjectId, toObjectType, toObjectId, null, ChangeAttribution.FromHttpContext(context));
                return Results.NoContent();
            });

            var objectsGroup = app.MapGroup("/crm/v3/objects/{objectType}/{objectId}/associations")
                .WithTags("Associations V3 (Objects)");

            objectsGroup.MapPut("/{toObjectType}/{toObjectId}/{associationTypeId}", (
                HttpContext context,
                [FromRoute] string objectType,
                [FromRoute] string objectId,
                [FromRoute] string toObjectType,
                [FromRoute] string toObjectId,
                [FromRoute] string associationTypeId,
                AssociationGraph graph,
                CommandBus commandBus) =>
            {
                var typeId = graph.ResolveTypeId(objectType, toObjectType, associationTypeId);
                if (!graph.TryValidateAssociationType(objectType, toObjectType, typeId, null, out var error))
                {
                    return CrmRouteHelpers.ToErrorResult(
                        WriteValidationResult.InvalidRequest(error ?? "Invalid association type."));
                }

                var edge = commandBus.CreateAssociation(
                    objectType, objectId, toObjectType, toObjectId, typeId, null, null, ChangeAttribution.FromHttpContext(context));

                return Results.Ok(new
                {
                    fromObjectTypeId = objectType,
                    fromObjectId = edge.FromObjectId,
                    toObjectTypeId = toObjectType,
                    toObjectId = edge.ToObjectId,
                    labels = new[] { edge.Label }.Where(l => l != null).ToArray()
                });
            });

            objectsGroup.MapGet("/{toObjectType}", (
                [FromRoute] string objectType,
                [FromRoute] string objectId,
                [FromRoute] string toObjectType,
                AssociationGraph graph) =>
            {
                var edges = graph.GetAssociations(objectType, objectId, toObjectType);
                return Results.Ok(new { results = FormatEdgeResults(edges), paging = (object?)null });
            });

            objectsGroup.MapDelete("/{toObjectType}/{toObjectId}/{associationTypeId}", (
                HttpContext context,
                [FromRoute] string objectType,
                [FromRoute] string objectId,
                [FromRoute] string toObjectType,
                [FromRoute] string toObjectId,
                [FromRoute] string associationTypeId,
                AssociationGraph graph,
                CommandBus commandBus) =>
            {
                var typeId = graph.ResolveTypeId(objectType, toObjectType, associationTypeId);
                commandBus.DeleteAssociation(objectType, objectId, toObjectType, toObjectId, typeId, ChangeAttribution.FromHttpContext(context));
                return Results.NoContent();
            });
        }

        internal static void RegisterAssociationsV4(WebApplication app)
        {
            var group = app.MapGroup("/crm/v4/associations")
                .WithTags("Associations V4");

            app.MapGet("/crm/v4/objects/{objectType}/{objectId}/associations/{toObjectType}", ListObjectAssociations);

            app.MapPut("/crm/v4/objects/{fromObjectType}/{fromObjectId}/associations/default/{toObjectType}/{toObjectId}", (
                HttpContext context,
                [FromRoute] string fromObjectType,
                [FromRoute] string fromObjectId,
                [FromRoute] string toObjectType,
                [FromRoute] string toObjectId,
                AssociationGraph graph,
                CommandBus commandBus) =>
            {
                var attribution = ChangeAttribution.FromHttpContext(context);
                var defaultTypeId = graph.ResolveDefaultTypeId(fromObjectType, toObjectType);
                var edge = commandBus.CreateAssociation(
                    fromObjectType, fromObjectId, toObjectType, toObjectId, defaultTypeId, null, null, attribution);

                return Results.Ok(new
                {
                    fromObjectTypeId = edge.FromObjectTypeId,
                    fromObjectId = edge.FromObjectId,
                    toObjectTypeId = edge.ToObjectTypeId,
                    toObjectId = edge.ToObjectId,
                    labels = edge.Label is not null ? new[] { edge.Label } : Array.Empty<string>()
                });
            });

            app.MapPut("/crm/v4/objects/{fromObjectType}/{fromObjectId}/associations/{toObjectType}/{toObjectId}", (
                HttpContext context,
                [FromRoute] string fromObjectType,
                [FromRoute] string fromObjectId,
                [FromRoute] string toObjectType,
                [FromRoute] string toObjectId,
                [FromBody] AssociationType[] types,
                AssociationGraph graph,
                CommandBus commandBus) =>
            {
                foreach (var t in types)
                {
                    if (!graph.TryValidateAssociationType(fromObjectType, toObjectType, t.AssociationTypeId, t.AssociationCategory, out var error))
                    {
                        return CrmRouteHelpers.ToErrorResult(
                            WriteValidationResult.InvalidRequest(error ?? "Invalid association type."));
                    }
                }

                var attribution = ChangeAttribution.FromHttpContext(context);
                var edges = new List<AssociationEdge>(types.Length);
                foreach (var t in types)
                {
                    edges.Add(commandBus.CreateAssociation(
                        fromObjectType, fromObjectId, toObjectType, toObjectId, t.AssociationTypeId, t.AssociationCategory, null, attribution));
                }

                return Results.Ok(new
                {
                    fromObjectTypeId = fromObjectType,
                    fromObjectId,
                    toObjectTypeId = toObjectType,
                    toObjectId,
                    labels = edges.Select(e => e.Label).Where(l => l != null).ToArray()
                });
            });

            app.MapDelete("/crm/v4/objects/{fromObjectType}/{fromObjectId}/associations/{toObjectType}/{toObjectId}", (
                HttpContext context,
                [FromRoute] string fromObjectType,
                [FromRoute] string fromObjectId,
                [FromRoute] string toObjectType,
                [FromRoute] string toObjectId,
                CommandBus commandBus) =>
            {
                commandBus.DeleteAssociation(fromObjectType, fromObjectId, toObjectType, toObjectId, null, ChangeAttribution.FromHttpContext(context));
                return Results.NoContent();
            });

            group.MapPost("/{fromObjectType}/{toObjectType}/batch/read", (
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromBody] BatchReadRequest request,
                AssociationGraph graph,
                TimeProvider timeProvider) =>
            {
                var results = graph.GetAssociationsBatch(request.Inputs.Select(i => i.Id), fromObjectType, toObjectType);
                return Results.Ok(FormatBatchReadResponse(results, timeProvider));
            });

            group.MapPost("/{fromObjectType}/{toObjectType}/batch/create", (
                HttpContext context,
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromBody] BatchCreateRequest request,
                AssociationGraph graph,
                CommandBus commandBus,
                TimeProvider timeProvider) =>
            {
                foreach (var item in request.Inputs)
                {
                    foreach (var t in item.Types)
                    {
                        if (!graph.TryValidateAssociationType(fromObjectType, toObjectType, t.AssociationTypeId, t.AssociationCategory, out var error))
                        {
                            return CrmRouteHelpers.ToErrorResult(
                                WriteValidationResult.InvalidRequest(error ?? "Invalid association type."));
                        }
                    }
                }

                var attribution = ChangeAttribution.FromHttpContext(context);
                var created = new List<AssociationEdge>();
                foreach (var item in request.Inputs)
                {
                    foreach (var t in item.Types)
                    {
                        created.Add(commandBus.CreateAssociation(
                            fromObjectType, item.From.Id, toObjectType, item.To.Id, t.AssociationTypeId, t.AssociationCategory, null, attribution));
                    }
                }

                return Results.Ok(new
                {
                    status = "COMPLETE",
                    results = created.Select(a => new
                    {
                        from = new { id = a.FromObjectId },
                        to = FormatEdgeResults([a])
                    }).ToArray(),
                    startedAt = timeProvider.GetUtcNow().UtcDateTime,
                    completedAt = timeProvider.GetUtcNow().UtcDateTime
                });
            });

            group.MapPost("/{fromObjectType}/{toObjectType}/batch/labels", (
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromBody] BatchLabelsRequest request) =>
            {
                return Results.Ok(new
                {
                    status = "COMPLETE",
                    results = request.Inputs.Select(i => new
                    {
                        from = new { id = i.From.Id },
                        to = new { id = i.To.Id },
                        labels = i.Labels
                    }).ToArray()
                });
            });

            group.MapPost("/{fromObjectType}/{toObjectType}/batch/archive", (
                HttpContext context,
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromBody] BatchArchiveRequest request,
                CommandBus commandBus) =>
            {
                var attribution = ChangeAttribution.FromHttpContext(context);
                foreach (var item in request.Inputs)
                {
                    if (item.Types.Length == 0)
                    {
                        commandBus.DeleteAssociation(fromObjectType, item.From.Id, toObjectType, item.To.Id, null, attribution);
                    }
                    else
                    {
                        foreach (var t in item.Types)
                        {
                            commandBus.DeleteAssociation(fromObjectType, item.From.Id, toObjectType, item.To.Id, t.AssociationTypeId, attribution);
                        }
                    }
                }

                return Results.NoContent();
            });

            var schemaGroup = app.MapGroup("/crm/v4/associations/{fromObjectType}/{toObjectType}/labels")
                .WithTags("Association Schemas V4");

            schemaGroup.MapGet("", (
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                AssociationGraph graph) =>
            {
                var types = graph.GetAssociationTypes(fromObjectType, toObjectType);
                return Results.Ok(new
                {
                    results = types.Select(t => new
                    {
                        category = t.Category,
                        typeId = t.TypeId,
                        label = t.Label ?? t.Name
                    }).ToArray()
                });
            });

            schemaGroup.MapPost("", (
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromBody] CreateAssociationTypeRequest request,
                AssociationGraph graph) =>
            {
                var spec = graph.CreateCustomAssociationType(
                    fromObjectType,
                    toObjectType,
                    request.Name ?? request.Label ?? "custom_association",
                    request.Label ?? request.Name);

                return Results.Created($"/crm/v4/associations/{fromObjectType}/{toObjectType}/labels/{spec.TypeId}", new
                {
                    category = spec.Category,
                    typeId = spec.TypeId,
                    label = spec.Label ?? spec.Name
                });
            });

            schemaGroup.MapPut("/{associationTypeId}", (
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromRoute] string associationTypeId,
                [FromBody] UpdateAssociationTypeRequest request,
                AssociationGraph graph) =>
            {
                if (!int.TryParse(associationTypeId, out var typeId)) return Results.NotFound();
                var updated = graph.UpdateCustomAssociationType(typeId, request.Label);
                if (updated is null) return Results.NotFound();

                return Results.Ok(new
                {
                    category = updated.Category,
                    typeId = updated.TypeId,
                    label = updated.Label ?? updated.Name
                });
            });

            schemaGroup.MapDelete("/{associationTypeId}", (
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromRoute] string associationTypeId,
                AssociationGraph graph) =>
            {
                if (!int.TryParse(associationTypeId, out var typeId)) return Results.NotFound();
                return graph.DeleteCustomAssociationType(typeId) ? Results.NoContent() : Results.NotFound();
            });
        }

        internal static void RegisterAssociationLabelWritesV202609(WebApplication app)
        {
            var group = app.MapGroup("/crm/associations/2026-09/{fromObjectType}/{toObjectType}/labels")
                .WithTags("Association Schemas V202609");

            group.MapPost("", (
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromBody] CreateAssociationTypeRequest request,
                AssociationGraph graph) =>
            {
                var label = request.Label ?? request.Name;
                if (string.IsNullOrWhiteSpace(label))
                {
                    return Results.BadRequest("An association label is required.");
                }

                var spec = graph.CreateCustomAssociationType(fromObjectType, toObjectType, label, label);
                return Results.Created(
                    $"/crm/associations/2026-09/{fromObjectType}/{toObjectType}/labels/{spec.TypeId}",
                    new
                    {
                        results = new[]
                        {
                            new
                            {
                                category = spec.Category,
                                typeId = spec.TypeId,
                                label = spec.Label ?? spec.Name
                            }
                        }
                    });
            });

            group.MapPut("", ([FromBody] UpdateAssociationLabelRequest request, AssociationGraph graph) =>
            {
                if (request.AssociationTypeId is null || string.IsNullOrWhiteSpace(request.Label))
                {
                    return Results.BadRequest("An association type ID and label are required.");
                }

                return graph.UpdateCustomAssociationType(request.AssociationTypeId.Value, request.Label) is not null
                    ? Results.NoContent()
                    : Results.NotFound();
            });
        }

        internal static IResult ListObjectAssociations(
            [FromRoute] string objectType,
            [FromRoute] string objectId,
            [FromRoute] string toObjectType,
            AssociationGraph graph)
        {
            var edges = graph.GetAssociations(objectType, objectId, toObjectType);
            return Results.Ok(new { results = FormatEdgeResults(edges), paging = (object?)null });
        }

        internal static void RegisterAssociationsV202509(WebApplication app) =>
            RegisterAssociationsV202509Group(app, "/crm/v202509/associations", "Associations V202509");

        internal static void RegisterAssociationsV202509AtKiotaPath(WebApplication app) =>
            RegisterAssociationsV202509Group(app, "/crm/associations/2025-09", "Associations V202509 (Kiota Path)");

        private static void RegisterAssociationsV202509Group(WebApplication app, string basePath, string tag)
        {
            var group = app.MapGroup(basePath).WithTags(tag);

            group.MapPost("/{fromObjectType}/{toObjectType}/batch/read", (
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromBody] BatchReadRequest request,
                AssociationGraph graph,
                TimeProvider timeProvider) =>
            {
                var results = graph.GetAssociationsBatch(request.Inputs.Select(i => i.Id), fromObjectType, toObjectType);
                return Results.Ok(FormatBatchReadResponse(results, timeProvider));
            });

            group.MapPost("/{fromObjectType}/{toObjectType}/batch/create", (
                HttpContext context,
                [FromRoute] string fromObjectType,
                [FromRoute] string toObjectType,
                [FromBody] BatchCreateRequest request,
                AssociationGraph graph,
                CommandBus commandBus,
                TimeProvider timeProvider) =>
            {
                foreach (var item in request.Inputs)
                {
                    foreach (var t in item.Types)
                    {
                        if (!graph.TryValidateAssociationType(fromObjectType, toObjectType, t.AssociationTypeId, t.AssociationCategory, out var error))
                        {
                            return CrmRouteHelpers.ToErrorResult(
                                WriteValidationResult.InvalidRequest(error ?? "Invalid association type."));
                        }
                    }
                }

                var attribution = ChangeAttribution.FromHttpContext(context);
                var created = new List<AssociationEdge>();
                foreach (var item in request.Inputs)
                {
                    foreach (var t in item.Types)
                    {
                        created.Add(commandBus.CreateAssociation(
                            fromObjectType, item.From.Id, toObjectType, item.To.Id, t.AssociationTypeId, t.AssociationCategory, null, attribution));
                    }
                }

                return Results.Ok(new
                {
                    status = "COMPLETE",
                    results = created.Select(a => new
                    {
                        from = new { id = a.FromObjectId },
                        to = FormatEdgeResults([a])
                    }).ToArray(),
                    startedAt = timeProvider.GetUtcNow().UtcDateTime,
                    completedAt = timeProvider.GetUtcNow().UtcDateTime
                });
            });

            group.MapPost("/{fromObjectType}/{toObjectType}/batch/archive", ArchiveAssociationsV202509);
        }

        private static IResult ArchiveAssociationsV202509(
            HttpContext context,
            [FromRoute] string fromObjectType,
            [FromRoute] string toObjectType,
            [FromBody] BatchAssociationArchiveRequest request,
            CommandBus commandBus)
        {
            var attribution = ChangeAttribution.FromHttpContext(context);
            foreach (var input in request.Inputs)
            {
                foreach (var to in input.To)
                {
                    commandBus.DeleteAssociation(fromObjectType, input.From.Id, toObjectType, to.Id, null, attribution);
                }
            }

            return Results.NoContent();
        }

        internal record BatchReadRequest
        {
            [JsonPropertyName("inputs")]
            public ObjectIdInput[] Inputs { get; init; } = [];
        }

        internal record ObjectIdInput
        {
            [JsonPropertyName("id")]
            public string Id { get; init; } = string.Empty;
        }

        internal record BatchCreateRequestV3
        {
            [JsonPropertyName("inputs")]
            public AssociationInputV3[] Inputs { get; init; } = [];
        }

        internal record AssociationInputV3
        {
            [JsonPropertyName("from")]
            public ObjectIdInput From { get; init; } = new();
            [JsonPropertyName("to")]
            public ObjectIdInput To { get; init; } = new();
            [JsonPropertyName("type")]
            public string Type { get; init; } = string.Empty;
        }

        internal record BatchArchiveRequestV3
        {
            [JsonPropertyName("inputs")]
            public AssociationInputV3[] Inputs { get; init; } = [];
        }

        internal record BatchCreateRequest
        {
            [JsonPropertyName("inputs")]
            public AssociationInput[] Inputs { get; init; } = [];
        }

        internal record AssociationInput
        {
            [JsonPropertyName("from")]
            public ObjectIdInput From { get; init; } = new();
            [JsonPropertyName("to")]
            public ObjectIdInput To { get; init; } = new();
            [JsonPropertyName("types")]
            public AssociationType[] Types { get; init; } = [];
        }

        internal record AssociationType
        {
            [JsonPropertyName("associationCategory")]
            public string AssociationCategory { get; init; } = string.Empty;
            [JsonPropertyName("associationTypeId")]
            public int AssociationTypeId { get; init; }
        }

        internal record BatchArchiveRequest
        {
            [JsonPropertyName("inputs")]
            public AssociationInput[] Inputs { get; init; } = [];
        }

        internal record BatchAssociationArchiveRequest
        {
            [System.Text.Json.Serialization.JsonPropertyName("inputs")]
            public BatchAssociationArchiveInput[] Inputs { get; init; } = [];
        }

        internal record BatchAssociationArchiveInput
        {
            [System.Text.Json.Serialization.JsonPropertyName("from")]
            public ArchiveObjectReference From { get; init; } = new();

            [System.Text.Json.Serialization.JsonPropertyName("to")]
            public ArchiveObjectReference[] To { get; init; } = [];
        }

        internal record ArchiveObjectReference
        {
            [System.Text.Json.Serialization.JsonPropertyName("id")]
            public string Id { get; init; } = string.Empty;
        }

        internal record BatchLabelsRequest(LabelInput[] Inputs);
        internal record LabelInput(ObjectIdInput From, ObjectIdInput To, string[] Labels);
        internal record CreateAssociationRequest(string AssociationTypeId, string AssociationCategory);
        internal record CreateAssociationTypeRequest(string? Name, string? Label);
        internal record UpdateAssociationTypeRequest(string Label);
        internal record UpdateAssociationLabelRequest(int? AssociationTypeId, string? Label);
    }
}
