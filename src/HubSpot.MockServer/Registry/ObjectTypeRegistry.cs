using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Registry;

public sealed class ObjectTypeRegistry : ISnapshotParticipant
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly HubSpotSimulatorOptions _options;

    private readonly Dictionary<string, ObjectTypeDefinition> _objectTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _aliasToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, PropertyMetadata>> _properties = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, PropertyGroupMetadata>> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, List<PropertyValidationRuleMetadata>>> _validations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, PipelineMetadata>> _pipelines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<SchemaAssociationDefMetadata>> _schemaAssociations = new(StringComparer.OrdinalIgnoreCase);

    private int _nextCustomSchemaId = 100001;
    private int _nextAssociationDefId = 1000;
    private int _nextPipelineId = 1;
    private int _nextStageId = 1;

    public ObjectTypeRegistry(TimeProvider timeProvider, HubSpotSimulatorOptions options)
    {
        _timeProvider = timeProvider;
        _options = options;
        SeedDefaults();
    }

    public string SnapshotKey => "objectTypeRegistry";

    private void SeedDefaults() => ObjectTypeCatalog.SeedStandardObjects(this, _timeProvider.GetUtcNow());

    internal void SeedObjectType(ObjectTypeDefinition definition)
    {
        _objectTypes[definition.ObjectTypeId] = definition;
        RegisterAliases(definition);
        _properties.TryAdd(definition.ObjectTypeId, new Dictionary<string, PropertyMetadata>(StringComparer.OrdinalIgnoreCase));
        _groups.TryAdd(definition.ObjectTypeId, new Dictionary<string, PropertyGroupMetadata>(StringComparer.OrdinalIgnoreCase));
        _validations.TryAdd(definition.ObjectTypeId, new Dictionary<string, List<PropertyValidationRuleMetadata>>(StringComparer.OrdinalIgnoreCase));
        _pipelines.TryAdd(definition.ObjectTypeId, new Dictionary<string, PipelineMetadata>(StringComparer.OrdinalIgnoreCase));
        _schemaAssociations.TryAdd(definition.ObjectTypeId, []);
    }

    internal void SeedProperty(PropertyMetadata property)
    {
        if (!_properties.TryGetValue(property.ObjectTypeId, out var map))
        {
            map = new Dictionary<string, PropertyMetadata>(StringComparer.OrdinalIgnoreCase);
            _properties[property.ObjectTypeId] = map;
        }

        map[property.Name] = property;
    }

    internal void SeedPropertyGroup(PropertyGroupMetadata group)
    {
        if (!_groups.TryGetValue(group.ObjectTypeId, out var map))
        {
            map = new Dictionary<string, PropertyGroupMetadata>(StringComparer.OrdinalIgnoreCase);
            _groups[group.ObjectTypeId] = map;
        }

        map[group.Name] = group;
    }

    internal void SeedPipeline(PipelineMetadata pipeline)
    {
        if (!_pipelines.TryGetValue(pipeline.ObjectTypeId, out var map))
        {
            map = new Dictionary<string, PipelineMetadata>(StringComparer.OrdinalIgnoreCase);
            _pipelines[pipeline.ObjectTypeId] = map;
        }

        map[pipeline.Id] = pipeline;
        AdvanceNextStageIdLocked(pipeline.Stages);
    }

    private void AdvanceNextStageIdLocked(IEnumerable<PipelineStageMetadata> stages)
    {
        foreach (var stage in stages)
        {
            if (int.TryParse(stage.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericId) &&
                numericId >= _nextStageId)
            {
                _nextStageId = numericId + 1;
            }
        }
    }

    private bool HasConflictingAliasLocked(string? alias, string? excludeObjectTypeId = null)
    {
        if (string.IsNullOrWhiteSpace(alias))
        {
            return false;
        }

        return _aliasToId.TryGetValue(alias, out var existingId) &&
               !string.Equals(existingId, excludeObjectTypeId, StringComparison.OrdinalIgnoreCase) &&
               _objectTypes.TryGetValue(existingId, out var existingDef) &&
               !existingDef.Archived;
    }

    private void TryRegisterAliasLocked(string? alias, string objectTypeId)
    {
        if (string.IsNullOrWhiteSpace(alias) || HasConflictingAliasLocked(alias, objectTypeId))
        {
            return;
        }

        _aliasToId[alias] = objectTypeId;
    }

    private void RegisterAliases(ObjectTypeDefinition def)
    {
        _aliasToId[def.ObjectTypeId] = def.ObjectTypeId;
        TryRegisterAliasLocked(def.Name, def.ObjectTypeId);
        TryRegisterAliasLocked($"p_{def.Name}", def.ObjectTypeId);
        TryRegisterAliasLocked(def.RouteSegment, def.ObjectTypeId);
        TryRegisterAliasLocked(def.SingularLabel, def.ObjectTypeId);
        TryRegisterAliasLocked(def.PluralLabel, def.ObjectTypeId);

        foreach (var alias in def.Aliases)
        {
            TryRegisterAliasLocked(alias, def.ObjectTypeId);
        }
    }

    public bool TryResolveObjectTypeId(string objectTypeOrAlias, out string canonicalObjectTypeId)
    {
        lock (_lock)
        {
            if (_aliasToId.TryGetValue(objectTypeOrAlias, out var id) &&
                _objectTypes.TryGetValue(id, out var def) &&
                !def.Archived)
            {
                canonicalObjectTypeId = id;
                return true;
            }

            canonicalObjectTypeId = string.Empty;
            return false;
        }
    }

    public string ResolveOrFallback(string objectTypeOrAlias)
    {
        lock (_lock)
        {
            return _aliasToId.TryGetValue(objectTypeOrAlias, out var id) ? id : objectTypeOrAlias;
        }
    }

    public ObjectTypeDefinition? GetObjectType(string objectTypeOrAlias, bool includeArchived = false)
    {
        lock (_lock)
        {
            if (_aliasToId.TryGetValue(objectTypeOrAlias, out var id) &&
                _objectTypes.TryGetValue(id, out var def))
            {
                return includeArchived || !def.Archived ? def : null;
            }

            return null;
        }
    }

    public IReadOnlyList<ObjectTypeDefinition> ListObjectTypes(bool includeArchived = false, bool customOnly = false)
    {
        lock (_lock)
        {
            return _objectTypes.Values
                .Where(d => (includeArchived || !d.Archived) && (!customOnly || d.IsCustom))
                .OrderBy(d => d.IsCustom)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public ObjectTypeDefinition CreateCustomSchema(
        string name,
        string singularLabel,
        string pluralLabel,
        string primaryDisplayProperty,
        List<string>? requiredProperties = null,
        List<string>? searchableProperties = null,
        List<string>? secondaryDisplayProperties = null,
        IEnumerable<PropertyMetadata>? initialProperties = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Schema name is required.", nameof(name));
        }

        lock (_lock)
        {
            var normalizedName = name.Trim();
            foreach (var candidateAlias in new[] { normalizedName, $"p_{normalizedName}", singularLabel, pluralLabel })
            {
                if (HasConflictingAliasLocked(candidateAlias))
                {
                    throw new InvalidOperationException(
                        $"An active object type or schema already uses the name or alias '{candidateAlias}'.");
                }
            }

            var initialPropertyList = initialProperties?.ToList();
            if (initialPropertyList != null)
            {
                var seenPropertyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in initialPropertyList)
                {
                    if (string.IsNullOrWhiteSpace(prop.Name))
                    {
                        throw new ArgumentException("Property name is required.", nameof(initialProperties));
                    }

                    var propName = prop.Name.Trim();
                    if (ObjectTypeCatalog.SystemPropertyNames.Contains(propName))
                    {
                        throw new InvalidOperationException(
                            $"Property '{propName}' is a reserved system property and cannot be defined on schema '{normalizedName}'.");
                    }

                    if (!seenPropertyNames.Add(propName))
                    {
                        throw new InvalidOperationException(
                            $"Duplicate property '{propName}' in schema '{normalizedName}'.");
                    }

                    prop.Name = propName;
                }
            }

            var now = _timeProvider.GetUtcNow();
            var id = $"2-{_nextCustomSchemaId++}";
            var def = new ObjectTypeDefinition
            {
                ObjectTypeId = id,
                Name = normalizedName,
                SingularLabel = singularLabel,
                PluralLabel = pluralLabel,
                RouteSegment = normalizedName,
                IsCustom = true,
                PrimaryDisplayProperty = primaryDisplayProperty,
                RequiredProperties = requiredProperties?.ToList() ?? [],
                SearchableProperties = searchableProperties?.ToList() ?? [primaryDisplayProperty],
                SecondaryDisplayProperties = secondaryDisplayProperties?.ToList() ?? [],
                Aliases = [normalizedName, $"p_{normalizedName}", id],
                CreatedAt = now,
                UpdatedAt = now
            };

            SeedObjectType(def);
            SeedPropertyGroup(new PropertyGroupMetadata
            {
                ObjectTypeId = id,
                Name = $"{name}_information",
                Label = $"{singularLabel} information",
                DisplayOrder = 0,
                CreatedAt = now,
                UpdatedAt = now
            });
            ObjectTypeCatalog.SeedSystemProperties(this, id, now);

            // Auto-seed primaryDisplayProperty & requiredProperties if not explicitly supplied
            if (initialPropertyList != null)
            {
                var order = 10;
                foreach (var prop in initialPropertyList)
                {
                    prop.ObjectTypeId = id;
                    prop.DisplayOrder = prop.DisplayOrder == 0 ? order++ : prop.DisplayOrder;
                    prop.CreatedAt = now;
                    prop.UpdatedAt = now;
                    SeedProperty(prop);
                }
            }

            if (!string.IsNullOrWhiteSpace(primaryDisplayProperty) && !_properties[id].ContainsKey(primaryDisplayProperty))
            {
                SeedProperty(new PropertyMetadata
                {
                    ObjectTypeId = id,
                    Name = primaryDisplayProperty,
                    Label = primaryDisplayProperty,
                    Type = "string",
                    FieldType = "text",
                    GroupName = $"{name}_information",
                    DisplayOrder = 10,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }

            foreach (var req in def.RequiredProperties)
            {
                if (!string.IsNullOrWhiteSpace(req) && !_properties[id].ContainsKey(req))
                {
                    SeedProperty(new PropertyMetadata
                    {
                        ObjectTypeId = id,
                        Name = req,
                        Label = req,
                        Type = "string",
                        FieldType = "text",
                        GroupName = $"{name}_information",
                        DisplayOrder = 11,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                }
            }

            return def;
        }
    }

    public ObjectTypeDefinition? UpdateCustomSchema(
        string objectTypeOrAlias,
        string? singularLabel = null,
        string? pluralLabel = null,
        string? primaryDisplayProperty = null,
        List<string>? requiredProperties = null,
        List<string>? searchableProperties = null,
        List<string>? secondaryDisplayProperties = null)
    {
        lock (_lock)
        {
            if (!_aliasToId.TryGetValue(objectTypeOrAlias, out var id) ||
                !_objectTypes.TryGetValue(id, out var def) ||
                !def.IsCustom ||
                def.Archived)
            {
                return null;
            }

            if (singularLabel != null && HasConflictingAliasLocked(singularLabel, id))
            {
                throw new InvalidOperationException($"An active object type or schema already uses the alias '{singularLabel}'.");
            }

            if (pluralLabel != null && HasConflictingAliasLocked(pluralLabel, id))
            {
                throw new InvalidOperationException($"An active object type or schema already uses the alias '{pluralLabel}'.");
            }

            if (singularLabel != null) def.SingularLabel = singularLabel;
            if (pluralLabel != null) def.PluralLabel = pluralLabel;
            if (primaryDisplayProperty != null) def.PrimaryDisplayProperty = primaryDisplayProperty;
            if (requiredProperties != null) def.RequiredProperties = [.. requiredProperties];
            if (searchableProperties != null) def.SearchableProperties = [.. searchableProperties];
            if (secondaryDisplayProperties != null) def.SecondaryDisplayProperties = [.. secondaryDisplayProperties];
            def.UpdatedAt = _timeProvider.GetUtcNow();
            RegisterAliases(def);
            return def;
        }
    }

    public bool DeleteCustomSchema(string objectTypeOrAlias)
    {
        lock (_lock)
        {
            if (!_aliasToId.TryGetValue(objectTypeOrAlias, out var id) ||
                !_objectTypes.TryGetValue(id, out var def) ||
                !def.IsCustom ||
                def.Archived)
            {
                return false;
            }

            def.Archived = true;
            def.UpdatedAt = _timeProvider.GetUtcNow();
            return true;
        }
    }

    // --- Properties ---

    public IReadOnlyList<PropertyMetadata> GetProperties(string objectTypeOrAlias, bool includeArchived = false)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            if (!_properties.TryGetValue(id, out var map))
            {
                return [];
            }

            return map.Values
                .Where(p => includeArchived || !p.Archived)
                .OrderBy(p => p.DisplayOrder)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public PropertyMetadata? GetProperty(string objectTypeOrAlias, string propertyName)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            return _properties.TryGetValue(id, out var map) &&
                   map.TryGetValue(propertyName, out var prop) &&
                   !prop.Archived
                ? prop
                : null;
        }
    }

    public IReadOnlyList<PropertyMetadata> GetCalculatedProperties(string? objectTypeOrAlias = null)
    {
        lock (_lock)
        {
            if (objectTypeOrAlias is not null)
            {
                var id = ResolveOrFallback(objectTypeOrAlias);
                return _properties.TryGetValue(id, out var map)
                    ? map.Values.Where(p => !p.Archived && (p.Calculated || p.Rollup is not null || !string.IsNullOrWhiteSpace(p.CalculationFormula))).ToList()
                    : [];
            }

            return _properties.Values
                .SelectMany(m => m.Values)
                .Where(p => !p.Archived && (p.Calculated || p.Rollup is not null || !string.IsNullOrWhiteSpace(p.CalculationFormula)))
                .ToList();
        }
    }

    public IReadOnlyList<string> GetUniquePropertyNames(string objectTypeOrAlias)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            if (!_properties.TryGetValue(id, out var map))
            {
                return [];
            }

            return map.Values
                .Where(p => !p.Archived && p.HasUniqueValue)
                .Select(p => p.Name)
                .ToList();
        }
    }

    public PropertyMetadata CreateProperty(
        string objectTypeOrAlias,
        string name,
        string label,
        string type,
        string fieldType,
        string? groupName = null,
        string? description = null,
        List<PropertyOptionMetadata>? options = null,
        int? displayOrder = null,
        bool calculated = false,
        string? calculationFormula = null,
        RollupConfig? rollup = null,
        bool hasUniqueValue = false)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Property name is required.", nameof(name));
        }

        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            if (!_properties.TryGetValue(id, out var map))
            {
                map = new Dictionary<string, PropertyMetadata>(StringComparer.OrdinalIgnoreCase);
                _properties[id] = map;
            }

            var normalizedName = name.Trim();
            if (map.ContainsKey(normalizedName))
            {
                throw new InvalidOperationException(
                    $"Property '{normalizedName}' already exists on object type '{id}'.");
            }

            var now = _timeProvider.GetUtcNow();
            var prop = new PropertyMetadata
            {
                ObjectTypeId = id,
                Name = normalizedName,
                Label = label,
                Type = type,
                FieldType = fieldType,
                GroupName = groupName ?? "default",
                Description = description,
                Options = options ?? [],
                HasUniqueValue = hasUniqueValue,
                Calculated = calculated || rollup is not null || !string.IsNullOrWhiteSpace(calculationFormula),
                CalculationFormula = calculationFormula,
                Rollup = rollup,
                DisplayOrder = displayOrder ?? map.Count,
                CreatedAt = now,
                UpdatedAt = now
            };

            map[normalizedName] = prop;
            return prop;
        }
    }

    public PropertyMetadata? UpdateProperty(
        string objectTypeOrAlias,
        string propertyName,
        string? label = null,
        string? description = null,
        string? groupName = null,
        List<PropertyOptionMetadata>? options = null,
        string? calculationFormula = null,
        RollupConfig? rollup = null,
        bool? hasUniqueValue = null)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            if (!_properties.TryGetValue(id, out var map) || !map.TryGetValue(propertyName, out var prop))
            {
                return null;
            }

            if (label != null) prop.Label = label;
            if (description != null) prop.Description = description;
            if (groupName != null) prop.GroupName = groupName;
            if (options != null) prop.Options = options;
            if (hasUniqueValue.HasValue) prop.HasUniqueValue = hasUniqueValue.Value;
            if (calculationFormula != null)
            {
                prop.CalculationFormula = calculationFormula;
                prop.Calculated = true;
            }
            if (rollup != null)
            {
                prop.Rollup = rollup;
                prop.Calculated = true;
            }

            prop.UpdatedAt = _timeProvider.GetUtcNow();
            return prop;
        }
    }

    public bool DeleteProperty(string objectTypeOrAlias, string propertyName)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            return _properties.TryGetValue(id, out var map) && map.Remove(propertyName);
        }
    }

    // --- Property Groups ---

    public IReadOnlyList<PropertyGroupMetadata> GetPropertyGroups(string objectTypeOrAlias)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            return _groups.TryGetValue(id, out var map)
                ? map.Values.OrderBy(g => g.DisplayOrder).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        }
    }

    public PropertyGroupMetadata? GetPropertyGroup(string objectTypeOrAlias, string groupName)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            return _groups.TryGetValue(id, out var map) ? map.GetValueOrDefault(groupName) : null;
        }
    }

    public PropertyGroupMetadata CreatePropertyGroup(string objectTypeOrAlias, string name, string label, int displayOrder = 0)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            if (!_groups.TryGetValue(id, out var map))
            {
                map = new Dictionary<string, PropertyGroupMetadata>(StringComparer.OrdinalIgnoreCase);
                _groups[id] = map;
            }

            var now = _timeProvider.GetUtcNow();
            var group = new PropertyGroupMetadata
            {
                ObjectTypeId = id,
                Name = name,
                Label = label,
                DisplayOrder = displayOrder,
                CreatedAt = now,
                UpdatedAt = now
            };
            map[name] = group;
            return group;
        }
    }

    public bool DeletePropertyGroup(string objectTypeOrAlias, string groupName)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            return _groups.TryGetValue(id, out var map) && map.Remove(groupName);
        }
    }

    // --- Property Validation Rules ---

    public IReadOnlyList<PropertyValidationRuleMetadata> GetValidationRules(string objectTypeOrAlias, string propertyName)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            return _validations.TryGetValue(id, out var map) && map.TryGetValue(propertyName, out var list)
                ? list.ToList()
                : [];
        }
    }

    public PropertyValidationRuleMetadata CreateValidationRule(
        string objectTypeOrAlias,
        string propertyName,
        string type,
        string pattern,
        string message,
        bool enabled = true,
        string? id = null)
    {
        lock (_lock)
        {
            var objectTypeId = ResolveOrFallback(objectTypeOrAlias);
            if (!_validations.TryGetValue(objectTypeId, out var map))
            {
                map = new Dictionary<string, List<PropertyValidationRuleMetadata>>(StringComparer.OrdinalIgnoreCase);
                _validations[objectTypeId] = map;
            }

            if (!map.TryGetValue(propertyName, out var list))
            {
                list = [];
                map[propertyName] = list;
            }

            var now = _timeProvider.GetUtcNow();
            var rule = new PropertyValidationRuleMetadata
            {
                Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString() : id,
                ObjectTypeId = objectTypeId,
                PropertyName = propertyName,
                Type = type,
                Pattern = pattern,
                Message = message,
                Enabled = enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            list.Add(rule);
            return rule;
        }
    }

    public PropertyValidationRuleMetadata? UpdateValidationRule(
        string objectTypeOrAlias,
        string propertyName,
        string validationId,
        string? type = null,
        string? pattern = null,
        string? message = null,
        bool? enabled = null)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            if (!_validations.TryGetValue(id, out var map) || !map.TryGetValue(propertyName, out var list))
            {
                return null;
            }

            var rule = list.FirstOrDefault(r => r.Id == validationId);
            if (rule is null)
            {
                return null;
            }

            if (type != null) rule.Type = type;
            if (pattern != null) rule.Pattern = pattern;
            if (message != null) rule.Message = message;
            if (enabled.HasValue) rule.Enabled = enabled.Value;
            rule.UpdatedAt = _timeProvider.GetUtcNow();
            return rule;
        }
    }

    public bool DeleteValidationRule(string objectTypeOrAlias, string propertyName, string validationId)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            if (!_validations.TryGetValue(id, out var map) || !map.TryGetValue(propertyName, out var list))
            {
                return false;
            }

            var removed = list.RemoveAll(r => r.Id == validationId);
            return removed > 0;
        }
    }

    // --- Pipelines & Stages ---

    public IReadOnlyList<PipelineMetadata> GetPipelines(string objectTypeOrAlias)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            return _pipelines.TryGetValue(id, out var map)
                ? map.Values.OrderBy(p => p.DisplayOrder).ThenBy(p => p.Label, StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        }
    }

    public PipelineMetadata? GetPipeline(string objectTypeOrAlias, string pipelineId)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            return _pipelines.TryGetValue(id, out var map) ? map.GetValueOrDefault(pipelineId) : null;
        }
    }

    public PipelineMetadata? FindPipelineById(string pipelineId)
    {
        lock (_lock)
        {
            foreach (var map in _pipelines.Values)
            {
                if (map.TryGetValue(pipelineId, out var pipeline))
                {
                    return pipeline;
                }
            }

            return null;
        }
    }

    public PipelineMetadata CreatePipeline(
        string objectTypeOrAlias,
        string label,
        int displayOrder = 0,
        IEnumerable<(string Label, int DisplayOrder, Dictionary<string, string>? Metadata)>? stages = null)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            if (!_pipelines.TryGetValue(id, out var map))
            {
                map = new Dictionary<string, PipelineMetadata>(StringComparer.OrdinalIgnoreCase);
                _pipelines[id] = map;
            }

            var now = _timeProvider.GetUtcNow();
            var pipelineId = (_nextPipelineId++).ToString(CultureInfo.InvariantCulture);
            var pipeline = new PipelineMetadata
            {
                Id = pipelineId,
                ObjectTypeId = id,
                Label = label,
                DisplayOrder = displayOrder,
                CreatedAt = now,
                UpdatedAt = now
            };

            if (stages != null)
            {
                foreach (var (sLabel, sOrder, sMeta) in stages)
                {
                    pipeline.Stages.Add(new PipelineStageMetadata
                    {
                        Id = (_nextStageId++).ToString(CultureInfo.InvariantCulture),
                        PipelineId = pipelineId,
                        Label = sLabel,
                        DisplayOrder = sOrder,
                        Metadata = sMeta is not null
                            ? new Dictionary<string, string>(sMeta, StringComparer.OrdinalIgnoreCase)
                            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                }
            }

            map[pipelineId] = pipeline;

            if (_objectTypes.TryGetValue(id, out var def))
            {
                def.SupportsPipelines = true;
            }

            return pipeline;
        }
    }

    public PipelineMetadata? UpdatePipeline(string objectTypeOrAlias, string pipelineId, string? label = null, int? displayOrder = null)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            if (!_pipelines.TryGetValue(id, out var map) || !map.TryGetValue(pipelineId, out var pipeline))
            {
                return null;
            }

            if (label != null) pipeline.Label = label;
            if (displayOrder.HasValue) pipeline.DisplayOrder = displayOrder.Value;
            pipeline.UpdatedAt = _timeProvider.GetUtcNow();
            return pipeline;
        }
    }

    public bool DeletePipeline(string objectTypeOrAlias, string pipelineId)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            return _pipelines.TryGetValue(id, out var map) && map.Remove(pipelineId);
        }
    }

    public PipelineStageMetadata? CreateStage(
        string objectTypeOrAlias,
        string pipelineId,
        string label,
        int displayOrder = 0,
        Dictionary<string, string>? metadata = null)
    {
        lock (_lock)
        {
            var pipeline = GetPipelineInternal(objectTypeOrAlias, pipelineId);
            if (pipeline is null)
            {
                return null;
            }

            var now = _timeProvider.GetUtcNow();
            var stage = new PipelineStageMetadata
            {
                Id = (_nextStageId++).ToString(CultureInfo.InvariantCulture),
                PipelineId = pipeline.Id,
                Label = label,
                DisplayOrder = displayOrder,
                Metadata = metadata is not null
                    ? new Dictionary<string, string>(metadata, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                CreatedAt = now,
                UpdatedAt = now
            };
            pipeline.Stages.Add(stage);
            pipeline.UpdatedAt = now;
            return stage;
        }
    }

    public PipelineStageMetadata? GetStage(string objectTypeOrAlias, string pipelineId, string stageId)
    {
        lock (_lock)
        {
            var pipeline = GetPipelineInternal(objectTypeOrAlias, pipelineId);
            return pipeline?.Stages.FirstOrDefault(s => s.Id == stageId);
        }
    }

    public IReadOnlyList<PipelineStageMetadata> GetStages(string objectTypeOrAlias, string pipelineId)
    {
        lock (_lock)
        {
            var pipeline = GetPipelineInternal(objectTypeOrAlias, pipelineId);
            return pipeline is null
                ? []
                : pipeline.Stages.OrderBy(s => s.DisplayOrder).ThenBy(s => s.Label, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public PipelineStageMetadata? UpdateStage(
        string objectTypeOrAlias,
        string pipelineId,
        string stageId,
        string? label = null,
        int? displayOrder = null,
        Dictionary<string, string>? metadata = null)
    {
        lock (_lock)
        {
            var pipeline = GetPipelineInternal(objectTypeOrAlias, pipelineId);
            var stage = pipeline?.Stages.FirstOrDefault(s => s.Id == stageId);
            if (stage is null)
            {
                return null;
            }

            if (label != null) stage.Label = label;
            if (displayOrder.HasValue) stage.DisplayOrder = displayOrder.Value;
            if (metadata != null) stage.Metadata = new Dictionary<string, string>(metadata, StringComparer.OrdinalIgnoreCase);
            stage.UpdatedAt = _timeProvider.GetUtcNow();
            return stage;
        }
    }

    public bool DeleteStage(string objectTypeOrAlias, string pipelineId, string stageId)
    {
        lock (_lock)
        {
            var pipeline = GetPipelineInternal(objectTypeOrAlias, pipelineId);
            return pipeline is not null && pipeline.Stages.RemoveAll(s => s.Id == stageId) > 0;
        }
    }

    private PipelineMetadata? GetPipelineInternal(string objectTypeOrAlias, string pipelineId)
    {
        var id = ResolveOrFallback(objectTypeOrAlias);
        return _pipelines.TryGetValue(id, out var map) && map.TryGetValue(pipelineId, out var pipeline)
            ? pipeline
            : null;
    }

    // --- Schema Association Definitions ---

    public SchemaAssociationDefMetadata CreateSchemaAssociationDefinition(
        string fromObjectTypeOrAlias,
        string toObjectTypeOrAlias,
        string name,
        string? label = null)
    {
        lock (_lock)
        {
            var fromId = ResolveOrFallback(fromObjectTypeOrAlias);
            var toId = ResolveOrFallback(toObjectTypeOrAlias);
            if (!_schemaAssociations.TryGetValue(fromId, out var list))
            {
                list = [];
                _schemaAssociations[fromId] = list;
            }

            var def = new SchemaAssociationDefMetadata
            {
                Id = (_nextAssociationDefId++).ToString(CultureInfo.InvariantCulture),
                FromObjectTypeId = fromId,
                ToObjectTypeId = toId,
                Name = name,
                Label = label ?? name,
                CreatedAt = _timeProvider.GetUtcNow()
            };
            list.Add(def);
            return def;
        }
    }

    public IReadOnlyList<SchemaAssociationDefMetadata> GetSchemaAssociationDefinitions(string objectTypeOrAlias)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            return _schemaAssociations.TryGetValue(id, out var list) ? list.ToList() : [];
        }
    }

    public bool DeleteSchemaAssociationDefinition(string objectTypeOrAlias, string associationId)
    {
        lock (_lock)
        {
            var id = ResolveOrFallback(objectTypeOrAlias);
            return _schemaAssociations.TryGetValue(id, out var list) && list.RemoveAll(a => a.Id == associationId) > 0;
        }
    }

    // --- Strict Write Validation ---

    public WriteValidationResult ValidateWrite(
        string objectTypeOrAlias,
        IReadOnlyDictionary<string, string?> properties,
        bool isCreate,
        bool allowSystemWrite = false,
        IReadOnlyDictionary<string, string?>? existingProperties = null)
    {
        lock (_lock)
        {
            if (!_aliasToId.TryGetValue(objectTypeOrAlias, out var canonicalId) ||
                !_objectTypes.TryGetValue(canonicalId, out var objectDef) ||
                objectDef.Archived)
            {
                if (!_options.StrictValidation)
                {
                    return WriteValidationResult.Success;
                }

                return WriteValidationResult.ObjectTypeNotFound(objectTypeOrAlias);
            }

            if (!_options.StrictValidation)
            {
                return WriteValidationResult.Success;
            }

            var errors = new List<PropertyValidationError>();
            var propDefs = _properties.GetValueOrDefault(canonicalId);
            var valRules = _validations.GetValueOrDefault(canonicalId);

            // Check required properties on create
            if (isCreate && objectDef.RequiredProperties.Count > 0)
            {
                foreach (var required in objectDef.RequiredProperties)
                {
                    if (!properties.TryGetValue(required, out var val) || string.IsNullOrWhiteSpace(val))
                    {
                        errors.Add(new PropertyValidationError(
                            required,
                            "MISSING_REQUIRED_PROPERTY",
                            $"Required property '{required}' was not provided for object type '{objectDef.Name}'."));
                    }
                }
            }

            // Validate each provided property
            foreach (var (propName, propValue) in properties)
            {
                if (propDefs is null || !propDefs.TryGetValue(propName, out var propDef) || propDef.Archived)
                {
                    errors.Add(new PropertyValidationError(
                        propName,
                        "PROPERTY_DOESNT_EXIST",
                        $"Property '{propName}' does not exist on object type '{objectDef.Name}' ({canonicalId})."));
                    continue;
                }

                if (propDef.ReadOnlyValue && !allowSystemWrite)
                {
                    errors.Add(new PropertyValidationError(
                        propName,
                        "READ_ONLY_VALUE",
                        $"Property '{propName}' is read-only and cannot be set directly."));
                    continue;
                }

                if (string.IsNullOrEmpty(propValue))
                {
                    continue;
                }

                // Dynamic pipeline / stage validation
                if (objectDef.SupportsPipelines &&
                    !string.IsNullOrEmpty(objectDef.PipelinePropertyName) &&
                    string.Equals(propName, objectDef.PipelinePropertyName, StringComparison.OrdinalIgnoreCase))
                {
                    var pipelines = _pipelines.GetValueOrDefault(canonicalId);
                    if (pipelines is { Count: > 0 })
                    {
                        if (!pipelines.TryGetValue(propValue, out var targetPipeline))
                        {
                            errors.Add(new PropertyValidationError(
                                propName,
                                "INVALID_OPTION",
                                $"Pipeline '{propValue}' is not valid for '{objectDef.Name}'."));
                        }
                        else if (!string.IsNullOrEmpty(objectDef.StagePropertyName) &&
                                 !TryGetPropertyIgnoreCase(properties, objectDef.StagePropertyName, out _) &&
                                 existingProperties is not null &&
                                 TryGetPropertyIgnoreCase(existingProperties, objectDef.StagePropertyName, out var existingStage) &&
                                 !string.IsNullOrEmpty(existingStage) &&
                                 !targetPipeline.Stages.Any(s => string.Equals(s.Id, existingStage, StringComparison.OrdinalIgnoreCase)))
                        {
                            errors.Add(new PropertyValidationError(
                                objectDef.StagePropertyName,
                                "INVALID_OPTION",
                                $"Stage '{existingStage}' is not valid for pipeline '{propValue}' on '{objectDef.Name}'."));
                        }
                    }

                    continue;
                }

                if (objectDef.SupportsPipelines &&
                    !string.IsNullOrEmpty(objectDef.StagePropertyName) &&
                    string.Equals(propName, objectDef.StagePropertyName, StringComparison.OrdinalIgnoreCase))
                {
                    var pipelines = _pipelines.GetValueOrDefault(canonicalId);
                    if (pipelines is { Count: > 0 })
                    {
                        string? effectivePipelineId = null;
                        if (!string.IsNullOrEmpty(objectDef.PipelinePropertyName))
                        {
                            if (TryGetPropertyIgnoreCase(properties, objectDef.PipelinePropertyName, out var pVal) && !string.IsNullOrEmpty(pVal))
                            {
                                effectivePipelineId = pVal;
                            }
                            else if (existingProperties != null &&
                                     TryGetPropertyIgnoreCase(existingProperties, objectDef.PipelinePropertyName, out var epVal) &&
                                     !string.IsNullOrEmpty(epVal))
                            {
                                effectivePipelineId = epVal;
                            }
                        }

                        var validStage = effectivePipelineId is not null
                            ? pipelines.TryGetValue(effectivePipelineId, out var p) && p.Stages.Any(s => string.Equals(s.Id, propValue, StringComparison.OrdinalIgnoreCase))
                            : pipelines.Values.Any(p => p.Stages.Any(s => string.Equals(s.Id, propValue, StringComparison.OrdinalIgnoreCase)));

                        if (!validStage)
                        {
                            errors.Add(new PropertyValidationError(
                                propName,
                                "INVALID_OPTION",
                                $"Stage '{propValue}' is not valid for '{objectDef.Name}'."));
                        }
                    }

                    continue;
                }

                // Type validation
                ValidatePropertyType(propDef, propValue, errors);

                // Custom validation rules
                if (valRules != null && valRules.TryGetValue(propName, out var rules))
                {
                    foreach (var rule in rules.Where(r => r.Enabled))
                    {
                        ValidateCustomRule(propName, propValue, rule, errors);
                    }
                }
            }

            return errors.Count == 0
                ? WriteValidationResult.Success
                : WriteValidationResult.Failed(errors);
        }
    }

    private static bool TryGetPropertyIgnoreCase(
        IReadOnlyDictionary<string, string?> properties,
        string key,
        out string? value)
    {
        if (properties.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var (k, v) in properties)
        {
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            {
                value = v;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static void ValidatePropertyType(PropertyMetadata propDef, string value, List<PropertyValidationError> errors)
    {
        switch (propDef.Type.ToLowerInvariant())
        {
            case "number":
                if (!decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
                {
                    errors.Add(new PropertyValidationError(
                        propDef.Name,
                        "INVALID_INTEGER",
                        $"'{value}' is not a valid number for property '{propDef.Name}'."));
                }

                break;

            case "bool":
                if (!string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new PropertyValidationError(
                        propDef.Name,
                        "INVALID_BOOLEAN",
                        $"'{value}' is not a valid boolean for property '{propDef.Name}'."));
                }

                break;

            case "date":
            case "datetime":
                if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) &&
                    !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
                {
                    errors.Add(new PropertyValidationError(
                        propDef.Name,
                        "INVALID_DATE",
                        $"'{value}' is not a valid date/datetime for property '{propDef.Name}'."));
                }

                break;

            case "enumeration":
                if (propDef.Options.Count > 0)
                {
                    var tokens = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    foreach (var token in tokens)
                    {
                        if (!propDef.Options.Any(o => string.Equals(o.Value, token, StringComparison.OrdinalIgnoreCase)))
                        {
                            errors.Add(new PropertyValidationError(
                                propDef.Name,
                                "INVALID_OPTION",
                                $"'{token}' is not a valid option for property '{propDef.Name}'. Valid options: {string.Join(", ", propDef.Options.Select(o => o.Value))}."));
                        }
                    }
                }

                break;
        }
    }

    private static void ValidateCustomRule(
        string propName,
        string value,
        PropertyValidationRuleMetadata rule,
        List<PropertyValidationError> errors)
    {
        switch (rule.Type.ToUpperInvariant())
        {
            case "REGEX":
                if (!string.IsNullOrEmpty(rule.Pattern) && !Regex.IsMatch(value, rule.Pattern))
                {
                    errors.Add(new PropertyValidationError(propName, "INVALID_FORMAT", rule.Message));
                }

                break;

            case "MIN_LENGTH":
                if (int.TryParse(rule.Pattern, out var minLen) && value.Length < minLen)
                {
                    errors.Add(new PropertyValidationError(propName, "INVALID_FORMAT", rule.Message));
                }

                break;

            case "MAX_LENGTH":
                if (int.TryParse(rule.Pattern, out var maxLen) && value.Length > maxLen)
                {
                    errors.Add(new PropertyValidationError(propName, "INVALID_FORMAT", rule.Message));
                }

                break;

            case "MIN_VALUE":
                if (decimal.TryParse(rule.Pattern, NumberStyles.Any, CultureInfo.InvariantCulture, out var minValue) &&
                    decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var actualMin) &&
                    actualMin < minValue)
                {
                    errors.Add(new PropertyValidationError(propName, "INVALID_FORMAT", rule.Message));
                }

                break;

            case "MAX_VALUE":
                if (decimal.TryParse(rule.Pattern, NumberStyles.Any, CultureInfo.InvariantCulture, out var maxValue) &&
                    decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var actualMax) &&
                    actualMax > maxValue)
                {
                    errors.Add(new PropertyValidationError(propName, "INVALID_FORMAT", rule.Message));
                }

                break;
        }
    }

    // --- Snapshot Participant ---

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            var data = new RegistrySnapshotData
            {
                NextCustomSchemaId = _nextCustomSchemaId,
                NextAssociationDefId = _nextAssociationDefId,
                NextPipelineId = _nextPipelineId,
                NextStageId = _nextStageId,
                ObjectTypes = _objectTypes.Values.ToList(),
                Properties = _properties.Values.SelectMany(m => m.Values).ToList(),
                Groups = _groups.Values.SelectMany(m => m.Values).ToList(),
                Validations = _validations.Values.SelectMany(m => m.Values).SelectMany(l => l).ToList(),
                Pipelines = _pipelines.Values.SelectMany(m => m.Values).ToList(),
                SchemaAssociations = _schemaAssociations.Values.SelectMany(l => l).ToList()
            };
            return JsonSerializer.SerializeToElement(data);
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        var data = JsonSerializer.Deserialize<RegistrySnapshotData>(state.GetRawText());
        if (data is null)
        {
            return;
        }

        lock (_lock)
        {
            ClearCollections();
            _nextCustomSchemaId = data.NextCustomSchemaId;
            _nextAssociationDefId = data.NextAssociationDefId;
            _nextPipelineId = data.NextPipelineId;
            _nextStageId = data.NextStageId;

            foreach (var def in data.ObjectTypes)
            {
                SeedObjectType(def);
            }

            foreach (var prop in data.Properties)
            {
                SeedProperty(prop);
            }

            foreach (var group in data.Groups)
            {
                SeedPropertyGroup(group);
            }

            foreach (var val in data.Validations)
            {
                if (!_validations.TryGetValue(val.ObjectTypeId, out var map))
                {
                    map = new Dictionary<string, List<PropertyValidationRuleMetadata>>(StringComparer.OrdinalIgnoreCase);
                    _validations[val.ObjectTypeId] = map;
                }

                if (!map.TryGetValue(val.PropertyName, out var list))
                {
                    list = [];
                    map[val.PropertyName] = list;
                }

                list.Add(val);
            }

            foreach (var pipeline in data.Pipelines)
            {
                SeedPipeline(pipeline);
            }

            foreach (var assoc in data.SchemaAssociations)
            {
                if (!_schemaAssociations.TryGetValue(assoc.FromObjectTypeId, out var list))
                {
                    list = [];
                    _schemaAssociations[assoc.FromObjectTypeId] = list;
                }

                list.Add(assoc);
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            ClearCollections();
            _nextCustomSchemaId = 100001;
            _nextAssociationDefId = 1000;
            _nextPipelineId = 1;
            _nextStageId = 1;
            SeedDefaults();
        }
    }

    private void ClearCollections()
    {
        _objectTypes.Clear();
        _aliasToId.Clear();
        _properties.Clear();
        _groups.Clear();
        _validations.Clear();
        _pipelines.Clear();
        _schemaAssociations.Clear();
    }

    private sealed class RegistrySnapshotData
    {
        public int NextCustomSchemaId { get; set; } = 100001;
        public int NextAssociationDefId { get; set; } = 1000;
        public int NextPipelineId { get; set; } = 1;
        public int NextStageId { get; set; } = 1;
        public List<ObjectTypeDefinition> ObjectTypes { get; set; } = [];
        public List<PropertyMetadata> Properties { get; set; } = [];
        public List<PropertyGroupMetadata> Groups { get; set; } = [];
        public List<PropertyValidationRuleMetadata> Validations { get; set; } = [];
        public List<PipelineMetadata> Pipelines { get; set; } = [];
        public List<SchemaAssociationDefMetadata> SchemaAssociations { get; set; } = [];
    }
}
