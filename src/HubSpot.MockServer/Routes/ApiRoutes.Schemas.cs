using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Repositories.Schema;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DamianH.HubSpot.MockServer.Routes;

internal static partial class ApiRoutes
{
    internal static void RegisterSchemasApi(WebApplication app)
    {
        RegisterSchemas(app, "/crm-object-schemas/v3/schemas");
        RegisterSchemas(app, "/crm/v3/schemas");
    }

    private static object FormatSchema(ObjectTypeRegistry registry, ObjectTypeDefinition def) => new
    {
        id = def.ObjectTypeId,
        objectTypeId = def.ObjectTypeId,
        name = def.Name,
        fullyQualifiedName = $"p_{def.Name}",
        labels = new Dictionary<string, string>
        {
            ["singular"] = def.SingularLabel,
            ["plural"] = def.PluralLabel
        },
        primaryDisplayProperty = def.PrimaryDisplayProperty,
        requiredProperties = def.RequiredProperties,
        searchableProperties = def.SearchableProperties,
        secondaryDisplayProperties = def.SecondaryDisplayProperties,
        properties = registry.GetProperties(def.ObjectTypeId).Select(p => new
        {
            name = p.Name,
            label = p.Label,
            type = p.Type,
            fieldType = p.FieldType,
            groupName = p.GroupName,
            description = p.Description,
            options = p.Options?.Select(o => new { label = o.Label, value = o.Value, displayOrder = o.DisplayOrder, hidden = o.Hidden }).ToArray(),
            hasUniqueValue = p.HasUniqueValue,
            displayOrder = p.DisplayOrder,
            createdAt = p.CreatedAt,
            updatedAt = p.UpdatedAt
        }).ToArray(),
        associations = registry.GetSchemaAssociationDefinitions(def.ObjectTypeId).Select(a => new
        {
            id = a.Id,
            fromObjectTypeId = a.FromObjectTypeId,
            toObjectTypeId = a.ToObjectTypeId,
            name = a.Name,
            label = a.Label,
            createdAt = a.CreatedAt,
            updatedAt = a.CreatedAt
        }).ToArray(),
        createdAt = def.CreatedAt,
        updatedAt = def.UpdatedAt,
        archived = def.Archived
    };

    private static void RegisterSchemas(WebApplication app, string basePath)
    {
        var v3 = app.MapGroup(basePath);

        v3.MapGet("", ([FromServices] ObjectTypeRegistry registry, bool? archived) =>
        {
            var schemas = registry.ListObjectTypes(includeArchived: archived ?? false, customOnly: true)
                .Select(d => FormatSchema(registry, d))
                .ToArray();
            return Results.Ok(new { results = schemas });
        });

        v3.MapGet("{objectType}", (ObjectTypeRegistry registry, string objectType) =>
        {
            var def = registry.GetObjectType(objectType);
            if (def is null || def.Archived)
            {
                return Results.NotFound(new { message = $"Schema not found for object type: {objectType}" });
            }

            return Results.Ok(FormatSchema(registry, def));
        });

        v3.MapPost("", (ObjectTypeRegistry registry, [FromBody] SchemaCreateRequest request) =>
        {
            var singular = request.Labels.TryGetValue("singular", out var s) ? s : request.Name;
            var plural = request.Labels.TryGetValue("plural", out var p) ? p : $"{singular}s";
            var props = request.Properties?.Select(pr => new PropertyMetadata
            {
                ObjectTypeId = request.Name,
                Name = pr.Name,
                Label = pr.Label,
                Type = pr.Type,
                FieldType = pr.FieldType,
                GroupName = pr.GroupName ?? $"{request.Name}_information",
                Description = pr.Description,
                HasUniqueValue = pr.HasUniqueValue,
                Options = pr.Options?.Select(o => new PropertyOptionMetadata
                {
                    Label = o.Label,
                    Value = o.Value,
                    DisplayOrder = o.DisplayOrder ?? 0,
                    Hidden = o.Hidden
                }).ToList() ?? [],
                DisplayOrder = pr.DisplayOrder ?? 0
            }).ToList();

            try
            {
                var def = registry.CreateCustomSchema(
                    request.Name,
                    singular,
                    plural,
                    request.PrimaryDisplayProperty,
                    request.RequiredProperties,
                    request.SearchableProperties,
                    request.SecondaryDisplayProperties,
                    props);

                return Results.Created($"{basePath}/{def.Name}", FormatSchema(registry, def));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new
                {
                    status = "error",
                    category = "VALIDATION_ERROR",
                    message = ex.Message
                });
            }
        });

        v3.MapPatch("{objectType}", (ObjectTypeRegistry registry, string objectType, [FromBody] SchemaUpdateRequest request) =>
        {
            string? singular = null;
            string? plural = null;
            if (request.Labels is not null)
            {
                request.Labels.TryGetValue("singular", out singular);
                request.Labels.TryGetValue("plural", out plural);
            }

            try
            {
                var def = registry.UpdateCustomSchema(
                    objectType,
                    singular,
                    plural,
                    request.PrimaryDisplayProperty,
                    request.RequiredProperties,
                    request.SearchableProperties,
                    request.SecondaryDisplayProperties);

                if (def is null)
                {
                    return Results.NotFound(new { message = $"Schema not found for object type: {objectType}" });
                }

                return Results.Ok(FormatSchema(registry, def));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new
                {
                    status = "error",
                    category = "VALIDATION_ERROR",
                    message = ex.Message
                });
            }
        });

        v3.MapDelete("{objectType}", (ObjectTypeRegistry registry, string objectType) =>
        {
            var deleted = registry.DeleteCustomSchema(objectType);
            if (!deleted)
            {
                return Results.NotFound(new { message = $"Schema not found for object type: {objectType}" });
            }

            return Results.NoContent();
        });

        var associations = v3.MapGroup("/{objectType}/associations");

        associations.MapPost("", (ObjectTypeRegistry registry, string objectType, [FromBody] AssociationDefinitionRequest request) =>
        {
            if (registry.GetObjectType(objectType) is null)
            {
                return Results.NotFound(new { message = $"Schema not found for object type: {objectType}" });
            }

            var definition = registry.CreateSchemaAssociationDefinition(
                objectType,
                request.ToObjectType,
                request.Name,
                request.Label);

            return Results.Created($"{basePath}/{objectType}/associations/{definition.Id}", definition);
        });

        associations.MapDelete("{associationId}", (ObjectTypeRegistry registry, string objectType, string associationId) =>
        {
            var deleted = registry.DeleteSchemaAssociationDefinition(objectType, associationId);
            return !deleted
                ? Results.NotFound(new { message = $"Association definition not found: {associationId}" })
                : Results.NoContent();
        });
    }
}

internal record SchemaCreateRequest(
    string Name,
    Dictionary<string, string> Labels,
    string PrimaryDisplayProperty,
    List<string>? RequiredProperties = null,
    List<string>? SearchableProperties = null,
    List<string>? SecondaryDisplayProperties = null,
    List<PropertyCreateRequest>? Properties = null
);

internal record SchemaUpdateRequest(
    Dictionary<string, string>? Labels = null,
    string? PrimaryDisplayProperty = null,
    List<string>? RequiredProperties = null,
    List<string>? SearchableProperties = null,
    List<string>? SecondaryDisplayProperties = null
);

internal record PropertyCreateRequest(
    string Name,
    string Label,
    string Type,
    string FieldType,
    string? GroupName = null,
    string? Description = null,
    List<PropertyOption>? Options = null,
    int? DisplayOrder = null,
    bool HasUniqueValue = false
);

internal record AssociationDefinitionRequest(
    string ToObjectType,
    string Name,
    string? Label = null
);
