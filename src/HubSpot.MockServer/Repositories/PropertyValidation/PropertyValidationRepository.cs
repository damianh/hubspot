using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Repositories.PropertyValidation;

internal class PropertyValidationRepository(TimeProvider timeProvider) : ISnapshotParticipant
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly Dictionary<string, List<JsonElement>> _validations = new();
    private readonly Dictionary<(string ObjectType, string PropertyName, string RuleType), ValidationRule> _rules = new();

    public int Order => 62;
    public string SnapshotKey => "propertyValidations";

    private static string GetKey(string objectType, string propertyName) => $"{objectType}:{propertyName}";

    public Task<List<JsonElement>> GetValidationsAsync(string objectType, string propertyName)
    {
        lock (_lock)
        {
            var key = GetKey(objectType, propertyName);
            return Task.FromResult(
                _validations.TryGetValue(key, out var validations)
                    ? validations.ToList()
                    : []);
        }
    }

    public Task<JsonElement> CreateValidationAsync(string objectType, string propertyName, JsonElement validation)
    {
        lock (_lock)
        {
            var key = GetKey(objectType, propertyName);
            var validationId = Guid.NewGuid().ToString();
            var now = _timeProvider.GetUtcNow().ToString("o");

            var validationObject = JsonSerializer.SerializeToElement(new
            {
                id = validationId,
                objectType,
                propertyName,
                type = validation.TryGetProperty("type", out var type) ? type.GetString() : "REGEX",
                pattern = validation.TryGetProperty("pattern", out var pattern) ? pattern.GetString() : "",
                message = validation.TryGetProperty("message", out var message) ? message.GetString() : "Validation failed",
                enabled = validation.TryGetProperty("enabled", out var enabled) ? enabled.GetBoolean() : true,
                createdAt = now,
                updatedAt = now
            });

            if (!_validations.TryGetValue(key, out var validations))
            {
                validations = [];
                _validations[key] = validations;
            }
            validations.Add(validationObject);

            return Task.FromResult(validationObject);
        }
    }

    public Task<JsonElement?> UpdateValidationAsync(string objectType, string propertyName, string validationId, JsonElement updates)
    {
        lock (_lock)
        {
            var key = GetKey(objectType, propertyName);
            if (!_validations.TryGetValue(key, out var validations))
            {
                return Task.FromResult<JsonElement?>(null);
            }

            var index = validations.FindIndex(v =>
                v.TryGetProperty("id", out var id) && id.GetString() == validationId);

            if (index < 0)
            {
                return Task.FromResult<JsonElement?>(null);
            }

            var existing = validations[index];
            var updated = JsonSerializer.SerializeToElement(new
            {
                id = validationId,
                objectType,
                propertyName,
                type = updates.TryGetProperty("type", out var type) ? type.GetString() : existing.GetProperty("type").GetString(),
                pattern = updates.TryGetProperty("pattern", out var pattern) ? pattern.GetString() : existing.GetProperty("pattern").GetString(),
                message = updates.TryGetProperty("message", out var message) ? message.GetString() : existing.GetProperty("message").GetString(),
                enabled = updates.TryGetProperty("enabled", out var enabled) ? enabled.GetBoolean() : existing.GetProperty("enabled").GetBoolean(),
                createdAt = existing.GetProperty("createdAt").GetString(),
                updatedAt = _timeProvider.GetUtcNow().ToString("o")
            });

            validations[index] = updated;
            return Task.FromResult<JsonElement?>(updated);
        }
    }

    public Task<bool> DeleteValidationAsync(string objectType, string propertyName, string validationId)
    {
        lock (_lock)
        {
            var key = GetKey(objectType, propertyName);
            if (!_validations.TryGetValue(key, out var validations))
            {
                return Task.FromResult(false);
            }

            var index = validations.FindIndex(v =>
                v.TryGetProperty("id", out var id) && id.GetString() == validationId);

            if (index < 0)
            {
                return Task.FromResult(false);
            }

            validations.RemoveAt(index);
            return Task.FromResult(true);
        }
    }

    public record ValidationRule(string RuleType, string[] RuleArguments, bool ShouldApplyNormalization);

    public Dictionary<string, ValidationRule[]> GetRulesByProperty(string objectType)
    {
        lock (_lock)
        {
            return _rules
                .Where(entry => entry.Key.ObjectType == objectType)
                .GroupBy(entry => entry.Key.PropertyName, entry => entry.Value)
                .ToDictionary(group => group.Key, group => group.ToArray());
        }
    }

    public ValidationRule[] GetRules(string objectType, string propertyName)
    {
        lock (_lock)
        {
            return _rules
                .Where(entry => entry.Key.ObjectType == objectType && entry.Key.PropertyName == propertyName)
                .Select(entry => entry.Value)
                .ToArray();
        }
    }

    public ValidationRule? GetRule(string objectType, string propertyName, string ruleType)
    {
        lock (_lock)
        {
            return _rules.GetValueOrDefault((objectType, propertyName, ruleType));
        }
    }

    public void PutRule(
        string objectType,
        string propertyName,
        string ruleType,
        string[]? ruleArguments,
        bool? shouldApplyNormalization)
    {
        lock (_lock)
        {
            var key = (objectType, propertyName, ruleType);
            if (_rules.TryGetValue(key, out var current))
            {
                _rules[key] = current with
                {
                    RuleArguments = ruleArguments ?? current.RuleArguments,
                    ShouldApplyNormalization = shouldApplyNormalization ?? current.ShouldApplyNormalization
                };
            }
            else
            {
                _rules[key] = new ValidationRule(ruleType, ruleArguments ?? [], shouldApplyNormalization ?? false);
            }
        }
    }

    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);

    private sealed record RuleEntrySnapshot(string ObjectType, string PropertyName, string RuleType, ValidationRule Rule);

    private sealed record PropertyValidationSnapshot(
        Dictionary<string, List<JsonElement>> Validations,
        List<RuleEntrySnapshot> Rules);

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            var validations = _validations.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToList());
            var rules = _rules.Select(kvp => new RuleEntrySnapshot(
                kvp.Key.ObjectType,
                kvp.Key.PropertyName,
                kvp.Key.RuleType,
                kvp.Value)).ToList();
            return JsonSerializer.SerializeToElement(new PropertyValidationSnapshot(validations, rules), SnapshotOptions);
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        lock (_lock)
        {
            _validations.Clear();
            _rules.Clear();
            if (state.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (state.TryGetProperty("validations", out _) || state.TryGetProperty("rules", out _))
            {
                var snapshot = state.Deserialize<PropertyValidationSnapshot>(SnapshotOptions);
                if (snapshot is null) return;

                if (snapshot.Validations is not null)
                {
                    foreach (var (key, list) in snapshot.Validations)
                    {
                        _validations[key] = list.Select(v => v.Clone()).ToList();
                    }
                }

                if (snapshot.Rules is not null)
                {
                    foreach (var entry in snapshot.Rules)
                    {
                        _rules[(entry.ObjectType, entry.PropertyName, entry.RuleType)] = entry.Rule;
                    }
                }

                return;
            }

            var legacySnapshot = state.Deserialize<Dictionary<string, List<JsonElement>>>(SnapshotOptions);
            if (legacySnapshot is null) return;

            foreach (var (key, list) in legacySnapshot)
            {
                _validations[key] = list.Select(v => v.Clone()).ToList();
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _validations.Clear();
            _rules.Clear();
        }
    }
}
