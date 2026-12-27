using DamianH.HubSpot.MockServer.Registry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DamianH.HubSpot.MockServer.Routes;

internal static partial class ApiRoutes
{
    internal static partial class Pipelines
    {
        private static object FormatPipeline(PipelineMetadata p) => new
        {
            id = p.Id,
            label = p.Label,
            displayOrder = p.DisplayOrder,
            stages = p.Stages.OrderBy(s => s.DisplayOrder).Select(s => new
            {
                id = s.Id,
                label = s.Label,
                displayOrder = s.DisplayOrder,
                metadata = s.Metadata,
                createdAt = s.CreatedAt,
                updatedAt = s.UpdatedAt
            }).ToArray(),
            createdAt = p.CreatedAt,
            updatedAt = p.UpdatedAt
        };

        internal static void RegisterPipelinesV3(WebApplication app)
        {
            var group = app.MapGroup("/crm/v3/pipelines/{objectType}")
                .WithTags("Pipelines V3");

            group.MapGet("", ([FromRoute] string objectType, ObjectTypeRegistry registry) =>
            {
                var pipelines = registry.GetPipelines(objectType);
                return Results.Ok(new { results = pipelines.Select(FormatPipeline).ToArray() });
            });

            group.MapPost("", (
                [FromRoute] string objectType,
                [FromBody] CreatePipelineRequest request,
                ObjectTypeRegistry registry) =>
            {
                var pipeline = registry.CreatePipeline(objectType, request.Label, request.DisplayOrder);

                if (request.Stages is not null)
                {
                    foreach (var s in request.Stages)
                    {
                        registry.CreateStage(objectType, pipeline.Id, s.Label, s.DisplayOrder, s.Metadata);
                    }
                }

                var fresh = registry.GetPipeline(objectType, pipeline.Id) ?? pipeline;
                return Results.Created($"/crm/v3/pipelines/{objectType}/{fresh.Id}", FormatPipeline(fresh));
            });

            group.MapGet("/{pipelineId}", (
                [FromRoute] string objectType,
                [FromRoute] string pipelineId,
                ObjectTypeRegistry registry) =>
            {
                var pipeline = registry.GetPipeline(objectType, pipelineId);
                return pipeline is null ? Results.NotFound() : Results.Ok(FormatPipeline(pipeline));
            });

            group.MapPatch("/{pipelineId}", (
                [FromRoute] string objectType,
                [FromRoute] string pipelineId,
                [FromBody] UpdatePipelineRequest request,
                ObjectTypeRegistry registry) =>
            {
                var pipeline = registry.UpdatePipeline(objectType, pipelineId, request.Label, request.DisplayOrder);
                return pipeline is null ? Results.NotFound() : Results.Ok(FormatPipeline(pipeline));
            });

            group.MapDelete("/{pipelineId}", (
                [FromRoute] string objectType,
                [FromRoute] string pipelineId,
                ObjectTypeRegistry registry) =>
            {
                return registry.DeletePipeline(objectType, pipelineId) ? Results.NoContent() : Results.NotFound();
            });

            var stagesGroup = app.MapGroup("/crm/v3/pipelines/{objectType}/{pipelineId}/stages")
                .WithTags("Pipeline Stages V3");

            stagesGroup.MapGet("", ([FromRoute] string objectType, [FromRoute] string pipelineId, ObjectTypeRegistry registry) =>
            {
                var stages = registry.GetStages(objectType, pipelineId);
                return Results.Ok(new
                {
                    results = stages.Select(s => new
                    {
                        id = s.Id,
                        label = s.Label,
                        displayOrder = s.DisplayOrder,
                        metadata = s.Metadata,
                        createdAt = s.CreatedAt,
                        updatedAt = s.UpdatedAt
                    }).ToArray()
                });
            });

            stagesGroup.MapPost("", (
                [FromRoute] string objectType,
                [FromRoute] string pipelineId,
                [FromBody] CreateStageRequest request,
                ObjectTypeRegistry registry) =>
            {
                var stage = registry.CreateStage(objectType, pipelineId, request.Label, request.DisplayOrder, request.Metadata);
                return stage is null
                    ? Results.NotFound()
                    : Results.Created($"/crm/v3/pipelines/{objectType}/{pipelineId}/stages/{stage.Id}", new
                    {
                        id = stage.Id,
                        label = stage.Label,
                        displayOrder = stage.DisplayOrder,
                        metadata = stage.Metadata,
                        createdAt = stage.CreatedAt,
                        updatedAt = stage.UpdatedAt
                    });
            });

            stagesGroup.MapGet("/{stageId}", (
                [FromRoute] string objectType,
                [FromRoute] string pipelineId,
                [FromRoute] string stageId,
                ObjectTypeRegistry registry) =>
            {
                var stage = registry.GetStage(objectType, pipelineId, stageId);
                return stage is null
                    ? Results.NotFound()
                    : Results.Ok(new
                    {
                        id = stage.Id,
                        label = stage.Label,
                        displayOrder = stage.DisplayOrder,
                        metadata = stage.Metadata,
                        createdAt = stage.CreatedAt,
                        updatedAt = stage.UpdatedAt
                    });
            });

            stagesGroup.MapPatch("/{stageId}", (
                [FromRoute] string objectType,
                [FromRoute] string pipelineId,
                [FromRoute] string stageId,
                [FromBody] UpdateStageRequest request,
                ObjectTypeRegistry registry) =>
            {
                var stage = registry.UpdateStage(objectType, pipelineId, stageId, request.Label, request.DisplayOrder, request.Metadata);
                return stage is null
                    ? Results.NotFound()
                    : Results.Ok(new
                    {
                        id = stage.Id,
                        label = stage.Label,
                        displayOrder = stage.DisplayOrder,
                        metadata = stage.Metadata,
                        createdAt = stage.CreatedAt,
                        updatedAt = stage.UpdatedAt
                    });
            });

            stagesGroup.MapDelete("/{stageId}", (
                [FromRoute] string objectType,
                [FromRoute] string pipelineId,
                [FromRoute] string stageId,
                ObjectTypeRegistry registry) =>
            {
                return registry.DeleteStage(objectType, pipelineId, stageId) ? Results.NoContent() : Results.NotFound();
            });
        }

        internal record CreatePipelineRequest(
            string Label,
            int DisplayOrder = 0,
            CreateStageRequest[]? Stages = null);

        internal record UpdatePipelineRequest(
            string? Label = null,
            int? DisplayOrder = null);

        internal record CreateStageRequest(
            string Label,
            int DisplayOrder = 0,
            Dictionary<string, string>? Metadata = null);

        internal record UpdateStageRequest(
            string? Label = null,
            int? DisplayOrder = null,
            Dictionary<string, string>? Metadata = null);
    }
}
