using System.Text.Json;

namespace DamianH.HubSpot.MockServer.Repositories.Transcription;

internal class TranscriptionRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Transcription> _transcriptions = new();

    public TranscriptionRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public Task<Transcription> CreateTranscriptionAsync(string engagementId, JsonElement body)
    {
        lock (_lock)
        {
            var transcription = new Transcription
            {
                Id = Guid.NewGuid().ToString(),
                EngagementId = engagementId,
                Text = body.TryGetProperty("text", out var text) ? text.GetString() : "",
                Confidence = body.TryGetProperty("confidence", out var conf) ? conf.GetDouble() : 1.0,
                Language = body.TryGetProperty("language", out var lang) ? lang.GetString() : "en",
                CreatedAt = _timeProvider.GetUtcNow()
            };

            _transcriptions[engagementId] = transcription;
            return Task.FromResult(transcription);
        }
    }

    public Task<Transcription?> GetTranscriptionAsync(string engagementId)
    {
        lock (_lock)
        {
            _transcriptions.TryGetValue(engagementId, out var transcription);
            return Task.FromResult(transcription);
        }
    }

    public Task DeleteTranscriptionAsync(string engagementId)
    {
        lock (_lock)
        {
            _transcriptions.Remove(engagementId);
        }
        return Task.CompletedTask;
    }
}
