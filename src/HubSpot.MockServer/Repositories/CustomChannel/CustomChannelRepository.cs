namespace DamianH.HubSpot.MockServer.Repositories.CustomChannel;

internal class CustomChannelRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, CustomChannelData> _channels = new();
    private long _nextChannelId = 1;

    public CustomChannelRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public CustomChannelData CreateChannel(string name, string? accountId = null)
    {
        lock (_lock)
        {
            var id = (++_nextChannelId).ToString();
            var now = _timeProvider.GetUtcNow();

            var channel = new CustomChannelData
            {
                Id = id,
                AccountId = accountId ?? "default-account",
                Name = name,
                CreatedAt = now,
                Active = true
            };

            _channels[id] = channel;

            return channel;
        }
    }

    public CustomChannelData? GetChannel(string channelId)
    {
        lock (_lock)
        {
            return _channels.GetValueOrDefault(channelId);
        }
    }

    public List<CustomChannelData> ListChannels()
    {
        lock (_lock)
        {
            return _channels.Values.OrderBy(c => c.CreatedAt).ToList();
        }
    }

    public CustomChannelData? UpdateChannel(string channelId, string? name = null, bool? active = null)
    {
        lock (_lock)
        {
            if (!_channels.TryGetValue(channelId, out var channel))
            {
                return null;
            }

            if (name != null)
            {
                channel.Name = name;
            }

            if (active.HasValue)
            {
                channel.Active = active.Value;
            }

            return channel;
        }
    }

    public bool DeleteChannel(string channelId)
    {
        lock (_lock)
        {
            return _channels.Remove(channelId);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _channels.Clear();
            _nextChannelId = 1;
        }
    }
}
