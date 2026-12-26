namespace DamianH.HubSpot.MockServer.Registry;

public sealed class ObjectTypeDefinition
{
    public required string ObjectTypeId { get; set; }
    public required string Name { get; set; }
    public required string SingularLabel { get; set; }
    public required string PluralLabel { get; set; }
    public string? RouteSegment { get; set; }
    public bool IsCustom { get; set; }
    public bool Archived { get; set; }
    public string PrimaryDisplayProperty { get; set; } = "name";
    public List<string> SecondaryDisplayProperties { get; set; } = [];
    public List<string> RequiredProperties { get; set; } = [];
    public List<string> SearchableProperties { get; set; } = [];
    public List<string> Aliases { get; set; } = [];
    public bool SupportsPipelines { get; set; }
    public string? PipelinePropertyName { get; set; }
    public string? StagePropertyName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PropertyOptionMetadata
{
    public required string Value { get; set; }
    public required string Label { get; set; }
    public string? Description { get; set; }
    public int DisplayOrder { get; set; }
    public bool Hidden { get; set; }
}

public sealed class RollupConfig
{
    public required string TargetObjectType { get; set; }
    public required string TargetProperty { get; set; }
    public required string Aggregation { get; set; } // SUM, COUNT, AVG, MIN, MAX
    public string? FilterProperty { get; set; }
    public string? FilterValue { get; set; }
}

public sealed class PropertyMetadata
{
    public required string Name { get; set; }
    public required string Label { get; set; }
    public required string Type { get; set; } // string, number, datetime, date, bool, enumeration
    public required string FieldType { get; set; } // text, textarea, number, date, booleancheckbox, select, radio, checkbox, calculation_equation
    public required string ObjectTypeId { get; set; }
    public string GroupName { get; set; } = "default";
    public string? Description { get; set; }
    public List<PropertyOptionMetadata> Options { get; set; } = [];
    public bool Hidden { get; set; }
    public bool HasUniqueValue { get; set; }
    public bool ReadOnlyValue { get; set; }
    public bool ReadOnlyDefinition { get; set; }
    public bool Calculated { get; set; }
    public string? CalculationFormula { get; set; }
    public RollupConfig? Rollup { get; set; }
    public int DisplayOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public bool Archived { get; set; }
}

public sealed class PropertyGroupMetadata
{
    public required string Name { get; set; }
    public required string Label { get; set; }
    public required string ObjectTypeId { get; set; }
    public int DisplayOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PropertyValidationRuleMetadata
{
    public required string Id { get; set; }
    public required string ObjectTypeId { get; set; }
    public required string PropertyName { get; set; }
    public required string Type { get; set; } // REGEX, MIN_LENGTH, MAX_LENGTH, MIN_VALUE, MAX_VALUE
    public string Pattern { get; set; } = string.Empty;
    public string Message { get; set; } = "Validation failed";
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PipelineMetadata
{
    public required string Id { get; set; }
    public required string ObjectTypeId { get; set; }
    public required string Label { get; set; }
    public int DisplayOrder { get; set; }
    public List<PipelineStageMetadata> Stages { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PipelineStageMetadata
{
    public required string Id { get; set; }
    public required string PipelineId { get; set; }
    public required string Label { get; set; }
    public int DisplayOrder { get; set; }
    public Dictionary<string, string> Metadata { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class SchemaAssociationDefMetadata
{
    public required string Id { get; set; }
    public required string FromObjectTypeId { get; set; }
    public required string ToObjectTypeId { get; set; }
    public required string Name { get; set; }
    public string? Label { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed record PropertyValidationError(
    string Name,
    string Error,
    string Message)
{
    public bool IsValid => false;
    public string LocalizedErrorMessage => Message;
}

public sealed class WriteValidationResult
{
    public static WriteValidationResult Success { get; } = new(true, 200, null, null, []);

    private WriteValidationResult(
        bool isValid,
        int statusCode,
        string? category,
        string? message,
        IReadOnlyList<PropertyValidationError> errors)
    {
        IsValid = isValid;
        StatusCode = statusCode;
        Category = category;
        Message = message;
        Errors = errors;
    }

    public bool IsValid { get; }
    public int StatusCode { get; }
    public string? Category { get; }
    public string? Message { get; }
    public IReadOnlyList<PropertyValidationError> Errors { get; }

    public static WriteValidationResult ObjectTypeNotFound(string objectType) =>
        new(false, 404, "OBJECT_TYPE_NOT_FOUND", $"Object type '{objectType}' does not exist.", []);

    public static WriteValidationResult InvalidRequest(string message) =>
        new(false, 400, "VALIDATION_ERROR", message, []);

    public static WriteValidationResult Failed(IReadOnlyList<PropertyValidationError> errors) =>
        new(
            false,
            400,
            "VALIDATION_ERROR",
            $"Property values were not valid: {string.Join("; ", errors.Select(e => e.Message))}",
            errors);

    public static WriteValidationResult Conflict(
        string propertyName,
        string value,
        string existingRecordId,
        string? objectTypeId = null)
    {
        var message = string.Equals(objectTypeId, "0-1", StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(propertyName, "email", StringComparison.OrdinalIgnoreCase)
            ? $"Contact already exists. Existing ID: {existingRecordId}"
            : $"Property values were not valid: A record with unique property '{propertyName}' = '{value}' already exists. Existing ID: {existingRecordId}";

        return new(
            false,
            409,
            "CONFLICT",
            message,
            [new PropertyValidationError(propertyName, "DUPLICATE_VALUE", message)]);
    }

    public object ToHubSpotErrorBody() => new
    {
        status = "error",
        message = Message ?? "Validation error",
        correlationId = Guid.NewGuid().ToString(),
        category = Category ?? "VALIDATION_ERROR",
        errors = Errors.Select(e => new
        {
            isValid = false,
            message = e.Message,
            error = e.Error,
            name = e.Name,
            localizedErrorMessage = e.LocalizedErrorMessage
        }).ToArray()
    };
}
