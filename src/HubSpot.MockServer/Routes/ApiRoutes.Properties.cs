using System.Text.Json;
using DamianH.HubSpot.MockServer.Engines;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Repositories.PropertyValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DamianH.HubSpot.MockServer.Routes;

internal static partial class ApiRoutes
{
    internal static partial class Properties
    {
        private static object FormatProperty(PropertyMetadata p) => new
        {
            name = p.Name,
            label = p.Label,
            type = p.Type,
            fieldType = p.FieldType,
            groupName = p.GroupName,
            description = p.Description,
            options = p.Options?.Select(o => new { label = o.Label, value = o.Value, displayOrder = o.DisplayOrder, hidden = o.Hidden }).ToArray(),
            hidden = p.Hidden,
            hasUniqueValue = p.HasUniqueValue,
            displayOrder = p.DisplayOrder,
            calculated = p.Calculated,
            calculationFormula = p.CalculationFormula,
            rollup = p.Rollup,
            modificationMetadata = new { readOnlyValue = p.ReadOnlyValue, readOnlyDefinition = p.ReadOnlyDefinition },
            createdAt = p.CreatedAt,
            updatedAt = p.UpdatedAt
        };

        private static List<PropertyOptionMetadata>? ParseOptions(JsonElement? optionsElement)
        {
            if (optionsElement is null || optionsElement.Value.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var list = new List<PropertyOptionMetadata>();
            var order = 0;
            foreach (var item in optionsElement.Value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var val = item.GetString();
                    if (!string.IsNullOrEmpty(val))
                    {
                        list.Add(new PropertyOptionMetadata { Label = val, Value = val, DisplayOrder = order++ });
                    }
                }
                else if (item.ValueKind == JsonValueKind.Object)
                {
                    var value = item.TryGetProperty("value", out var v) ? v.GetString() : null;
                    var label = item.TryGetProperty("label", out var l) ? l.GetString() : value;
                    if (!string.IsNullOrEmpty(value))
                    {
                        list.Add(new PropertyOptionMetadata
                        {
                            Label = label ?? value,
                            Value = value,
                            DisplayOrder = item.TryGetProperty("displayOrder", out var d) && d.TryGetInt32(out var ord) ? ord : order++
                        });
                    }
                }
            }

            return list;
        }

        internal static void RegisterPropertyValidationsV3(WebApplication app)
        {
            var group = app.MapGroup("/crm/v3/properties/{objectType}/{propertyName}/validations")
                .WithTags("Property Validations V3");

            group.MapGet("", async (string objectType, string propertyName, PropertyValidationRepository repo) =>
            {
                var validations = await repo.GetValidationsAsync(objectType, propertyName);
                return Results.Ok(new { results = validations });
            });

            group.MapPost("", async (string objectType, string propertyName, JsonElement body, PropertyValidationRepository repo, ObjectTypeRegistry registry) =>
            {
                var validation = await repo.CreateValidationAsync(objectType, propertyName, body);
                var validationId = validation.TryGetProperty("id", out var id) ? id.GetString() : "";

                // Also register rule into ObjectTypeRegistry with the same ID for live write enforcement
                var ruleType = body.TryGetProperty("ruleType", out var rt) ? rt.GetString()
                    : body.TryGetProperty("type", out var t) ? t.GetString() : null;
                var ruleArgs = body.TryGetProperty("ruleArguments", out var ra) && ra.ValueKind == JsonValueKind.Array
                    ? ra.EnumerateArray().Select(x => x.ToString()).FirstOrDefault() ?? string.Empty
                    : body.TryGetProperty("pattern", out var p) ? p.GetString() ?? string.Empty : string.Empty;
                var message = body.TryGetProperty("message", out var msg) && !string.IsNullOrWhiteSpace(msg.GetString())
                    ? msg.GetString()!
                    : $"Validation failed for {propertyName} ({ruleType})";
                var enabled = !body.TryGetProperty("enabled", out var en) || en.ValueKind != JsonValueKind.False;
                if (!string.IsNullOrEmpty(ruleType))
                {
                    registry.CreateValidationRule(
                        objectType,
                        propertyName,
                        ruleType,
                        ruleArgs,
                        message,
                        enabled,
                        id: validationId);
                }

                return Results.Created($"/crm/v3/properties/{objectType}/{propertyName}/validations/{validationId}", validation);
            });

            group.MapPatch("/{validationId}", async (string objectType, string propertyName, string validationId, JsonElement body, PropertyValidationRepository repo, ObjectTypeRegistry registry) =>
            {
                var validation = await repo.UpdateValidationAsync(objectType, propertyName, validationId, body);
                if (!validation.HasValue)
                {
                    return Results.NotFound();
                }

                var ruleType = body.TryGetProperty("ruleType", out var rt) ? rt.GetString()
                    : body.TryGetProperty("type", out var t) ? t.GetString() : null;
                var ruleArgs = body.TryGetProperty("ruleArguments", out var ra) && ra.ValueKind == JsonValueKind.Array
                    ? ra.EnumerateArray().Select(x => x.ToString()).FirstOrDefault()
                    : body.TryGetProperty("pattern", out var p) ? p.GetString() : null;
                var message = body.TryGetProperty("message", out var msg) ? msg.GetString() : null;
                bool? enabled = body.TryGetProperty("enabled", out var en) && (en.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    ? en.GetBoolean()
                    : null;
                registry.UpdateValidationRule(objectType, propertyName, validationId, ruleType, ruleArgs, message, enabled);

                return Results.Ok(validation.Value);
            });

            group.MapDelete("/{validationId}", async (string objectType, string propertyName, string validationId, PropertyValidationRepository repo, ObjectTypeRegistry registry) =>
            {
                var deleted = await repo.DeleteValidationAsync(objectType, propertyName, validationId);
                if (deleted)
                {
                    registry.DeleteValidationRule(objectType, propertyName, validationId);
                }
                return deleted ? Results.NoContent() : Results.NotFound();
            });
        }

        internal static void RegisterPropertyValidationRules(WebApplication app)
        {
            RegisterPropertyValidationRules(app, "/crm/v3/property-validations", "Property Validations V3");
            RegisterPropertyValidationRules(app, "/crm/property-validations/2026-03", "Property Validations V202603");
            RegisterPropertyValidationRules(app, "/crm/property-validations/2026-09", "Property Validations V202609");
        }

        private static void RegisterPropertyValidationRules(WebApplication app, string prefix, string tag)
        {
            var group = app.MapGroup($"{prefix}/{{objectType}}").WithTags(tag);

            group.MapGet("", (string objectType, PropertyValidationRepository repo) => Results.Ok(new
            {
                results = repo.GetRulesByProperty(objectType).Select(entry => new
                {
                    propertyName = entry.Key,
                    propertyValidationRules = entry.Value
                })
            }));

            group.MapGet("/{propertyName}", (string objectType, string propertyName, PropertyValidationRepository repo) =>
                Results.Ok(new { results = repo.GetRules(objectType, propertyName) }));

            var ruleGroup = group.MapGroup("/{propertyName}/rule-type/{ruleType}");
            ruleGroup.MapGet("", (string objectType, string propertyName, string ruleType, PropertyValidationRepository repo) =>
            {
                var rule = repo.GetRule(objectType, propertyName, ruleType);
                return rule is null ? Results.NotFound() : Results.Ok(rule);
            });

            ruleGroup.MapPut("", (
                string objectType,
                string propertyName,
                string ruleType,
                ValidationRuleUpdate update,
                PropertyValidationRepository repo) =>
            {
                repo.PutRule(objectType, propertyName, ruleType, update.RuleArguments, update.ShouldApplyNormalization);
                return Results.NoContent();
            });
        }

        internal static void RegisterPropertiesV3(WebApplication app)
        {
            var group = app.MapGroup("/crm/v3/properties/{objectType}")
                .WithTags("Properties V3");

            group.MapGet("", ([FromRoute] string objectType, ObjectTypeRegistry registry) =>
            {
                var properties = registry.GetProperties(objectType);
                return Results.Ok(new { results = properties.Select(FormatProperty).ToArray() });
            });

            group.MapPost("", (
                [FromRoute] string objectType,
                [FromBody] CreatePropertyRequest request,
                ObjectTypeRegistry registry,
                CalculatedPropertyEngine calcEngine) =>
            {
                try
                {
                    var isCalc = (request.Calculated ?? false) || !string.IsNullOrWhiteSpace(request.CalculationFormula) || request.Rollup is not null;
                    var property = registry.CreateProperty(
                        objectType,
                        request.Name,
                        request.Label,
                        request.Type,
                        request.FieldType,
                        request.GroupName,
                        request.Description,
                        ParseOptions(request.Options),
                        calculated: isCalc,
                        calculationFormula: request.CalculationFormula,
                        rollup: request.Rollup,
                        hasUniqueValue: request.HasUniqueValue ?? false);

                    if (isCalc)
                    {
                        calcEngine.RecalculateAllForProperty(objectType, property.Name);
                    }

                    return Results.Created($"/crm/v3/properties/{objectType}/{property.Name}", FormatProperty(property));
                }
                catch (ArgumentException ex)
                {
                    return Results.BadRequest(new { status = "error", message = ex.Message, category = "VALIDATION_ERROR" });
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { status = "error", message = ex.Message, category = "CONFLICT" });
                }
            });

            group.MapGet("/{propertyName}", (
                [FromRoute] string objectType,
                [FromRoute] string propertyName,
                ObjectTypeRegistry registry) =>
            {
                var property = registry.GetProperty(objectType, propertyName);
                return property is null ? Results.NotFound() : Results.Ok(FormatProperty(property));
            });

            group.MapPatch("/{propertyName}", (
                [FromRoute] string objectType,
                [FromRoute] string propertyName,
                [FromBody] UpdatePropertyRequest request,
                ObjectTypeRegistry registry,
                CalculatedPropertyEngine calculatedProperties) =>
            {
                var property = registry.UpdateProperty(
                    objectType,
                    propertyName,
                    request.Label,
                    request.Description,
                    request.GroupName,
                    ParseOptions(request.Options),
                    request.CalculationFormula,
                    hasUniqueValue: request.HasUniqueValue);

                if (property is null)
                {
                    return Results.NotFound();
                }

                if (request.CalculationFormula is not null && property.Calculated)
                {
                    calculatedProperties.RecalculateAllForProperty(objectType, property.Name);
                }

                return Results.Ok(FormatProperty(property));
            });

            group.MapDelete("/{propertyName}", (
                [FromRoute] string objectType,
                [FromRoute] string propertyName,
                ObjectTypeRegistry registry) =>
            {
                var deleted = registry.DeleteProperty(objectType, propertyName);
                return deleted ? Results.NoContent() : Results.NotFound();
            });

            var groupsGroup = app.MapGroup("/crm/v3/properties/{objectType}/groups")
                .WithTags("Property Groups V3");

            groupsGroup.MapGet("", ([FromRoute] string objectType, ObjectTypeRegistry registry) =>
            {
                var groups = registry.GetPropertyGroups(objectType);
                return Results.Ok(new
                {
                    results = groups.Select(g => new
                    {
                        name = g.Name,
                        label = g.Label,
                        displayOrder = g.DisplayOrder,
                        createdAt = g.CreatedAt,
                        updatedAt = g.UpdatedAt
                    }).ToArray()
                });
            });

            groupsGroup.MapPost("", (
                [FromRoute] string objectType,
                [FromBody] CreatePropertyGroupRequest request,
                ObjectTypeRegistry registry) =>
            {
                var grp = registry.CreatePropertyGroup(objectType, request.Name, request.Label, request.DisplayOrder);
                return Results.Created($"/crm/v3/properties/{objectType}/groups/{grp.Name}", new
                {
                    name = grp.Name,
                    label = grp.Label,
                    displayOrder = grp.DisplayOrder,
                    createdAt = grp.CreatedAt,
                    updatedAt = grp.UpdatedAt
                });
            });

            groupsGroup.MapGet("/{groupName}", (
                [FromRoute] string objectType,
                [FromRoute] string groupName,
                ObjectTypeRegistry registry) =>
            {
                var grp = registry.GetPropertyGroup(objectType, groupName);
                return grp is null
                    ? Results.NotFound()
                    : Results.Ok(new
                    {
                        name = grp.Name,
                        label = grp.Label,
                        displayOrder = grp.DisplayOrder,
                        createdAt = grp.CreatedAt,
                        updatedAt = grp.UpdatedAt
                    });
            });

            groupsGroup.MapDelete("/{groupName}", (
                [FromRoute] string objectType,
                [FromRoute] string groupName,
                ObjectTypeRegistry registry) =>
            {
                return registry.DeletePropertyGroup(objectType, groupName) ? Results.NoContent() : Results.NotFound();
            });
        }

        internal static void RegisterPropertiesV202509(WebApplication app) =>
            RegisterPropertiesV202509Group(app, "/crm/v202509/properties/{objectType}", "Properties V202509");

        internal static void RegisterPropertiesV202509AtKiotaPath(WebApplication app) =>
            RegisterPropertiesV202509Group(app, "/crm/properties/2025-09/{objectType}", "Properties V202509 (Kiota Path)");

        private static void RegisterPropertiesV202509Group(WebApplication app, string basePath, string tag)
        {
            var group = app.MapGroup(basePath).WithTags(tag);

            group.MapGet("", ([FromRoute] string objectType, ObjectTypeRegistry registry) =>
            {
                var properties = registry.GetProperties(objectType);
                return Results.Ok(new { results = properties.Select(FormatProperty).ToArray() });
            });

            group.MapPost("", (
                [FromRoute] string objectType,
                [FromBody] CreatePropertyRequest request,
                ObjectTypeRegistry registry,
                CalculatedPropertyEngine calculatedProperties) =>
            {
                try
                {
                    var property = registry.CreateProperty(
                        objectType,
                        request.Name,
                        request.Label,
                        request.Type,
                        request.FieldType,
                        request.GroupName,
                        request.Description,
                        ParseOptions(request.Options),
                        calculated: request.Calculated ?? false,
                        calculationFormula: request.CalculationFormula,
                        rollup: request.Rollup,
                        hasUniqueValue: request.HasUniqueValue ?? false);

                    if (property.Calculated)
                    {
                        calculatedProperties.RecalculateAllForProperty(objectType, property.Name);
                    }

                    var pathPrefix = basePath.Replace("{objectType}", objectType, StringComparison.Ordinal);
                    return Results.Created($"{pathPrefix}/{property.Name}", FormatProperty(property));
                }
                catch (ArgumentException ex)
                {
                    return Results.BadRequest(new { status = "error", message = ex.Message, category = "VALIDATION_ERROR" });
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { status = "error", message = ex.Message, category = "CONFLICT" });
                }
            });
        }

        internal record CreatePropertyRequest(
            string Name,
            string Label,
            string Type,
            string FieldType,
            string? GroupName = null,
            string? Description = null,
            JsonElement? Options = null,
            bool? Calculated = null,
            string? CalculationFormula = null,
            RollupConfig? Rollup = null,
            bool? HasUniqueValue = null);

        internal record UpdatePropertyRequest(
            string? Label = null,
            string? Description = null,
            string? GroupName = null,
            JsonElement? Options = null,
            string? CalculationFormula = null,
            bool? HasUniqueValue = null);

        internal record CreatePropertyGroupRequest(
            string Name,
            string Label,
            int DisplayOrder = 0);

        internal record ValidationRuleUpdate(string[]? RuleArguments, bool? ShouldApplyNormalization);
    }
}
