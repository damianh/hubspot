using System.Text.Json;

namespace DamianH.HubSpot.MockServer.Repositories.ObjectLibrary;

public class ObjectLibraryRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, JsonElement> _objectLibraryItems = new();

    public ObjectLibraryRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public Task<List<JsonElement>> GetAllAsync()
    {
        lock (_lock)
        {
            return Task.FromResult(_objectLibraryItems.Values.ToList());
        }
    }

    public Task<JsonElement?> GetByObjectTypeAsync(string objectType)
    {
        lock (_lock)
        {
            return Task.FromResult(
                _objectLibraryItems.TryGetValue(objectType, out var item)
                    ? (JsonElement?)item
                    : null);
        }
    }

    public Task<JsonElement> CreateAsync(string objectType, JsonElement definition)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().ToString("o");
            var item = JsonSerializer.SerializeToElement(new
            {
                objectType,
                name = definition.TryGetProperty("name", out var name) ? name.GetString() : objectType,
                description = definition.TryGetProperty("description", out var desc) ? desc.GetString() : "",
                primaryDisplayProperty = definition.TryGetProperty("primaryDisplayProperty", out var pdp) ? pdp.GetString() : "name",
                properties = definition.TryGetProperty("properties", out var props) ? props : new JsonElement(),
                associations = definition.TryGetProperty("associations", out var assocs) ? assocs : new JsonElement(),
                createdAt = now,
                updatedAt = now
            });

            _objectLibraryItems[objectType] = item;
            return Task.FromResult(item);
        }
    }

    public Task<JsonElement?> UpdateAsync(string objectType, JsonElement updates)
    {
        lock (_lock)
        {
            if (!_objectLibraryItems.TryGetValue(objectType, out var existing))
            {
                return Task.FromResult<JsonElement?>(null);
            }

            var updated = JsonSerializer.SerializeToElement(new
            {
                objectType,
                name = updates.TryGetProperty("name", out var name) ? name.GetString() : existing.GetProperty("name").GetString(),
                description = updates.TryGetProperty("description", out var desc) ? desc.GetString() : existing.GetProperty("description").GetString(),
                primaryDisplayProperty = updates.TryGetProperty("primaryDisplayProperty", out var pdp) ? pdp.GetString() : existing.GetProperty("primaryDisplayProperty").GetString(),
                properties = updates.TryGetProperty("properties", out var props) ? props : existing.GetProperty("properties"),
                associations = updates.TryGetProperty("associations", out var assocs) ? assocs : existing.GetProperty("associations"),
                createdAt = existing.GetProperty("createdAt").GetString(),
                updatedAt = _timeProvider.GetUtcNow().ToString("o")
            });

            _objectLibraryItems[objectType] = updated;
            return Task.FromResult<JsonElement?>(updated);
        }
    }

    public Task DeleteAsync(string objectType)
    {
        lock (_lock)
        {
            _objectLibraryItems.Remove(objectType);
        }
        return Task.CompletedTask;
    }
}
