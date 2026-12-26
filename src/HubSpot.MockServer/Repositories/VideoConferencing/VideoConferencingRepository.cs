using System.Text.Json;

namespace DamianH.HubSpot.MockServer.Repositories.VideoConferencing;

internal class VideoConferencingRepository
{
    private static readonly string[] _callbackFields =
    [
        "createMeetingUrl", "updateMeetingUrl", "deleteMeetingUrl", "fetchAccountsUri", "userVerifyUrl"
    ];

    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, JsonElement> _settings = new();

    public VideoConferencingRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public Task<JsonElement?> GetSettingsAsync(string appId)
    {
        lock (_lock)
        {
            _settings.TryGetValue(appId, out var settings);
            return Task.FromResult<JsonElement?>(settings.ValueKind != JsonValueKind.Undefined ? settings : null);
        }
    }

    public Task<JsonElement> CreateSettingsAsync(string appId, JsonElement body)
    {
        lock (_lock)
        {
            var settings = CreateSettingsObject(appId, body);
            _settings[appId] = settings;
            return Task.FromResult(settings);
        }
    }

    public Task<JsonElement> UpdateSettingsAsync(string appId, JsonElement body)
    {
        lock (_lock)
        {
            var existing = _settings.GetValueOrDefault(appId);
            var settings = existing.ValueKind != JsonValueKind.Undefined
                ? MergeSettings(existing, body)
                : CreateSettingsObject(appId, body);

            _settings[appId] = settings;
            return Task.FromResult(settings);
        }
    }

    public Task DeleteSettingsAsync(string appId)
    {
        lock (_lock)
        {
            _settings.Remove(appId);
        }
        return Task.CompletedTask;
    }

    private JsonElement CreateSettingsObject(string appId, JsonElement body)
    {
        var settings = new Dictionary<string, object?>
        {
            ["id"] = appId,
            ["name"] = body.TryGetProperty("name", out var name) ? name.GetString() : "Video Conferencing App",
            ["url"] = body.TryGetProperty("url", out var url) ? url.GetString() : "",
            ["isReady"] = body.TryGetProperty("isReady", out var isReady) && isReady.GetBoolean(),
            ["createdAt"] = _timeProvider.GetUtcNow(),
            ["updatedAt"] = _timeProvider.GetUtcNow()
        };

        CopyCallbacks(body, settings);
        return JsonSerializer.SerializeToElement(settings);
    }

    private JsonElement MergeSettings(JsonElement existing, JsonElement updates)
    {
        var settings = JsonSerializer.Deserialize<Dictionary<string, object?>>(existing.GetRawText())
            ?? new Dictionary<string, object?>();

        if (updates.TryGetProperty("name", out var name))
        {
            settings["name"] = name.GetString();
        }

        if (updates.TryGetProperty("url", out var url))
        {
            settings["url"] = url.GetString();
        }

        if (updates.TryGetProperty("isReady", out var isReady))
        {
            settings["isReady"] = isReady.GetBoolean();
        }

        settings["updatedAt"] = _timeProvider.GetUtcNow();

        CopyCallbacks(updates, settings);
        return JsonSerializer.SerializeToElement(settings);
    }

    private static void CopyCallbacks(JsonElement body, Dictionary<string, object?> settings)
    {
        foreach (var field in _callbackFields)
        {
            if (body.TryGetProperty(field, out var value))
            {
                settings[field] = value.GetString();
            }
        }
    }
}
