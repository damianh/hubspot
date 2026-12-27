using System.Globalization;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Repositories.Schema;
using DamianH.HubSpot.MockServer.Storage;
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

    private static object FormatAssociationDefinition(AssociationTypeSpec spec) => new
    {
        id = spec.TypeId.ToString(CultureInfo.InvariantCulture),
        fromObjectTypeId = spec.FromObjectTypeId,
        toObjectTypeId = spec.ToObjectTypeId,
        name = spec.Name,
        label = spec.Label,
        createdAt = spec.CreatedAt,
        updatedAt = spec.UpdatedAt
    };

    private static object FormatSchema(ObjectTypeRegistry registry, AssociationGraph graph, ObjectTypeDefinition def) => new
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
        associations = graph.GetAssociationTypesForObject(def.ObjectTypeId).Select(FormatAssociationDefinition).ToArray(),
        createdAt = def.CreatedAt,
        updatedAt = def.UpdatedAt,
        archived = def.Archived
    };

    private static void RegisterSchemas(WebApplication app, string basePath)
    {
        var v3 = app.MapGroup(basePath);

        v3.MapGet("", ([FromServices] ObjectTypeRegistry registry, AssociationGraph graph, bool? archived) =>
        {
            var schemas = registry.ListObjectTypes(includeArchived: archived ?? false, customOnly: true)
                .Select(d => FormatSchema(registry, graph, d))
                .ToArray();
            return Results.Ok(new { results = schemas });
        });

        v3.MapGet("{objectType}", (ObjectTypeRegistry registry, AssociationGraph graph, string objectType) =>
        {
            var def = registry.GetObjectType(objectType);
            if (def is null || def.Archived)
            {
                return Results.NotFound(new { message = $"Schema not found for object type: {objectType}" });
            }

            return Results.Ok(FormatSchema(registry, graph, def));
        });

        v3.MapPost("", (ObjectTypeRegistry registry, AssociationGraph graph, [FromBody] SchemaCreateRequest request) =>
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

            var normalizedName = request.Name?.Trim() ?? string.Empty;
            var associatedTargets = new List<ObjectTypeDefinition>();
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var includeSelfAssociation = request.ShouldCreateSameObjectAssociation == true;

            if (request.AssociatedObjects is { Count: > 0 })
            {
                foreach (var target in request.AssociatedObjects)
                {
                    if (string.IsNullOrWhiteSpace(target))
                    {
                        return Results.BadRequest(new
                        {
                            status = "error",
                            category = "VALIDATION_ERROR",
                            message = "Associated object type cannot be empty."
                        });
                    }

                    var trimmedTarget = target.Trim();
                    if (!string.IsNullOrEmpty(normalizedName) &&
                        (string.Equals(trimmedTarget, normalizedName, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(trimmedTarget, $"p_{normalizedName}", StringComparison.OrdinalIgnoreCase)))
                    {
                        includeSelfAssociation = true;
                        continue;
                    }

                    var targetDef = registry.GetObjectType(trimmedTarget);
                    if (targetDef is null)
                    {
                        return Results.BadRequest(new
                        {
                            status = "error",
                            category = "VALIDATION_ERROR",
                            message = $"Associated object type '{trimmedTarget}' does not exist."
                        });
                    }

                    if (seenTargets.Add(targetDef.ObjectTypeId))
                    {
                        associatedTargets.Add(targetDef);
                    }
                }
            }

            try
            {
                var def = registry.CreateCustomSchema(
                    normalizedName,
                    singular,
                    plural,
                    request.PrimaryDisplayProperty,
                    request.RequiredProperties,
                    request.SearchableProperties,
                    request.SecondaryDisplayProperties,
                    props);

                foreach (var targetDef in associatedTargets)
                {
                    graph.CreateCustomAssociationType(
                        def.ObjectTypeId,
                        targetDef.ObjectTypeId,
                        $"{def.Name}_to_{targetDef.Name}");
                }

                if (includeSelfAssociation)
                {
                    graph.CreateCustomAssociationType(
                        def.ObjectTypeId,
                        def.ObjectTypeId,
                        $"{def.Name}_to_{def.Name}");
                }

                return Results.Created($"{basePath}/{def.Name}", FormatSchema(registry, graph, def));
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

        v3.MapPatch("{objectType}", (ObjectTypeRegistry registry, AssociationGraph graph, string objectType, [FromBody] SchemaUpdateRequest request) =>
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

                return Results.Ok(FormatSchema(registry, graph, def));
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

        associations.MapPost("", (ObjectTypeRegistry registry, AssociationGraph graph, string objectType, [FromBody] AssociationDefinitionRequest request) =>
        {
            var fromDef = registry.GetObjectType(objectType);
            if (fromDef is null)
            {
                return Results.NotFound(new { message = $"Schema not found for object type: {objectType}" });
            }

            if (!string.IsNullOrWhiteSpace(request.FromObjectTypeId))
            {
                var bodyFromDef = registry.GetObjectType(request.FromObjectTypeId.Trim());
                if (bodyFromDef is null || !string.Equals(bodyFromDef.ObjectTypeId, fromDef.ObjectTypeId, StringComparison.OrdinalIgnoreCase))
                {
                    return Results.BadRequest(new
                    {
                        status = "error",
                        category = "VALIDATION_ERROR",
                        message = $"fromObjectTypeId '{request.FromObjectTypeId}' does not match route object type '{objectType}'."
                    });
                }
            }

            var targetObjectType = !string.IsNullOrWhiteSpace(request.ToObjectType)
                ? request.ToObjectType.Trim()
                : request.ToObjectTypeId?.Trim();
            if (string.IsNullOrWhiteSpace(targetObjectType))
            {
                return Results.BadRequest(new
                {
                    status = "error",
                    category = "VALIDATION_ERROR",
                    message = "toObjectType or toObjectTypeId is required."
                });
            }

            var toDef = registry.GetObjectType(targetObjectType);
            if (toDef is null)
            {
                return Results.BadRequest(new
                {
                    status = "error",
                    category = "VALIDATION_ERROR",
                    message = $"Target object type '{targetObjectType}' does not exist."
                });
            }

            var name = !string.IsNullOrWhiteSpace(request.Name)
                ? request.Name.Trim()
                : $"{fromDef.Name}_to_{toDef.Name}";

            var spec = graph.CreateCustomAssociationType(
                fromDef.ObjectTypeId,
                toDef.ObjectTypeId,
                name,
                request.Label);

            return Results.Created(
                $"{basePath}/{objectType}/associations/{spec.TypeId}",
                FormatAssociationDefinition(spec));
        });

        associations.MapDelete("{associationId}", (ObjectTypeRegistry registry, AssociationGraph graph, string objectType, string associationId) =>
        {
            if (registry.GetObjectType(objectType) is null)
            {
                return Results.NotFound(new { message = $"Schema not found for object type: {objectType}" });
            }

            if (!int.TryParse(associationId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var typeId) ||
                !graph.DeleteCustomAssociationTypeForObject(objectType, typeId))
            {
                return Results.NotFound(new { message = $"Association definition not found: {associationId}" });
            }

            return Results.NoContent();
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
    List<PropertyCreateRequest>? Properties = null,
    List<string>? AssociatedObjects = null,
    bool? ShouldCreateSameObjectAssociation = null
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
    string? ToObjectType = null,
    string? ToObjectTypeId = null,
    string? FromObjectTypeId = null,
    string? Name = null,
    string? Label = null
);
