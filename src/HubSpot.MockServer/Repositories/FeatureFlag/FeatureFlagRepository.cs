using System.Text.Json;

namespace DamianH.HubSpot.MockServer.Repositories.FeatureFlag;

public class FeatureFlagRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, JsonElement> _featureFlags = new();

    public FeatureFlagRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public Task<List<JsonElement>> GetAllAsync()
    {
        lock (_lock)
        {
            return Task.FromResult(_featureFlags.Values.ToList());
        }
    }

    public Task<JsonElement?> GetAsync(string featureKey)
    {
        lock (_lock)
        {
            return Task.FromResult(
                _featureFlags.TryGetValue(featureKey, out var flag)
                    ? (JsonElement?)flag
                    : null);
        }
    }

    public Task<JsonElement> EnableAsync(string featureKey, JsonElement? configuration = null)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().ToString("o");
            var flag = JsonSerializer.SerializeToElement(new
            {
                key = featureKey,
                enabled = true,
                configuration = configuration ?? new JsonElement(),
                enabledAt = now,
                updatedAt = now
            });

            _featureFlags[featureKey] = flag;
            return Task.FromResult(flag);
        }
    }

    public Task<bool> DisableAsync(string featureKey)
    {
        lock (_lock)
        {
            if (!_featureFlags.TryGetValue(featureKey, out var existing))
            {
                return Task.FromResult(false);
            }

            var flag = JsonSerializer.SerializeToElement(new
            {
                key = featureKey,
                enabled = false,
                configuration = existing.TryGetProperty("configuration", out var config) ? config : new JsonElement(),
                enabledAt = existing.GetProperty("enabledAt").GetString(),
                updatedAt = _timeProvider.GetUtcNow().ToString("o")
            });

            _featureFlags[featureKey] = flag;
            return Task.FromResult(true);
        }
    }

    public Task<bool> DeleteAsync(string featureKey)
    {
        lock (_lock)
        {
            return Task.FromResult(_featureFlags.Remove(featureKey));
        }
    }
}
