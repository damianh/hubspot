using System.Collections.Concurrent;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Repositories.PropertyValidation;

internal class PropertyValidationRepository(TimeProvider timeProvider) : ISnapshotParticipant
{
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ConcurrentDictionary<string, List<JsonElement>> _validations = new();
    private readonly ConcurrentDictionary<(string ObjectType, string PropertyName, string RuleType), ValidationRule> _rules = new();

    public int Order => 62;
    public string SnapshotKey => "propertyValidations";

    private static string GetKey(string objectType, string propertyName) => $"{objectType}:{propertyName}";

    public Task<List<JsonElement>> GetValidationsAsync(string objectType, string propertyName)
    {
        var key = GetKey(objectType, propertyName);
        return Task.FromResult(
            _validations.TryGetValue(key, out var validations)
                ? validations.ToList()
                : []
        );
    }

    public Task<JsonElement> CreateValidationAsync(string objectType, string propertyName, JsonElement validation)
    {
        var key = GetKey(objectType, propertyName);
        var validationId = Guid.NewGuid().ToString();

        var validationObject = JsonSerializer.SerializeToElement(new
        {
            id = validationId,
            objectType,
            propertyName,
            type = validation.TryGetProperty("type", out var type) ? type.GetString() : "REGEX",
            pattern = validation.TryGetProperty("pattern", out var pattern) ? pattern.GetString() : "",
            message = validation.TryGetProperty("message", out var message) ? message.GetString() : "Validation failed",
            enabled = validation.TryGetProperty("enabled", out var enabled) ? enabled.GetBoolean() : true,
            createdAt = _timeProvider.GetUtcNow().ToString("o"),
            updatedAt = _timeProvider.GetUtcNow().ToString("o")
        });

        var validations = _validations.GetOrAdd(key, _ => []);
        validations.Add(validationObject);

        return Task.FromResult(validationObject);
    }

    public Task<JsonElement?> UpdateValidationAsync(string objectType, string propertyName, string validationId, JsonElement updates)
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

    public Task<bool> DeleteValidationAsync(string objectType, string propertyName, string validationId)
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

    public record ValidationRule(string RuleType, string[] RuleArguments, bool ShouldApplyNormalization);

    public Dictionary<string, ValidationRule[]> GetRulesByProperty(string objectType) => _rules
        .Where(entry => entry.Key.ObjectType == objectType)
        .GroupBy(entry => entry.Key.PropertyName, entry => entry.Value)
        .ToDictionary(group => group.Key, group => group.ToArray());

    public ValidationRule[] GetRules(string objectType, string propertyName) => _rules
        .Where(entry => entry.Key.ObjectType == objectType && entry.Key.PropertyName == propertyName)
        .Select(entry => entry.Value)
        .ToArray();

    public ValidationRule? GetRule(string objectType, string propertyName, string ruleType) =>
        _rules.GetValueOrDefault((objectType, propertyName, ruleType));

    public void PutRule(
        string objectType,
        string propertyName,
        string ruleType,
        string[]? ruleArguments,
        bool? shouldApplyNormalization) =>
        _rules.AddOrUpdate(
            (objectType, propertyName, ruleType),
            new ValidationRule(ruleType, ruleArguments ?? [], shouldApplyNormalization ?? false),
            (_, current) => current with
            {
                RuleArguments = ruleArguments ?? current.RuleArguments,
                ShouldApplyNormalization = shouldApplyNormalization ?? current.ShouldApplyNormalization
            });

    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);

    public JsonElement ExportSnapshot()
    {
        var snapshot = _validations.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToList());
        return JsonSerializer.SerializeToElement(snapshot, SnapshotOptions);
    }

    public void ImportSnapshot(JsonElement state)
    {
        Reset();
        var snapshot = state.Deserialize<Dictionary<string, List<JsonElement>>>(SnapshotOptions);
        if (snapshot is null) return;

        foreach (var (key, list) in snapshot)
        {
            _validations[key] = list.Select(v => v.Clone()).ToList();
        }
    }

    public void Reset()
    {
        _validations.Clear();
        _rules.Clear();
    }
}
