namespace DamianH.HubSpot.MockServer.Repositories.Campaign;

internal class CampaignRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Campaign> _campaigns = new();
    private int _nextId = 1;

    public CampaignRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public Campaign Create(Campaign campaign)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            campaign.Id = (_nextId++).ToString();
            campaign.CreatedAt = now;
            campaign.UpdatedAt = now;
            _campaigns[campaign.Id] = campaign;
            return campaign;
        }
    }

    public Campaign? GetById(string id)
    {
        lock (_lock)
        {
            _campaigns.TryGetValue(id, out var campaign);
            return campaign;
        }
    }

    public Campaign Update(string id, Campaign campaign)
    {
        lock (_lock)
        {
            if (!_campaigns.ContainsKey(id))
            {
                throw new KeyNotFoundException($"Campaign {id} not found");
            }

            campaign.Id = id;
            campaign.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            _campaigns[id] = campaign;
            return campaign;
        }
    }

    public void Delete(string id)
    {
        lock (_lock)
        {
            _campaigns.Remove(id);
        }
    }

    public IEnumerable<Campaign> GetAll()
    {
        lock (_lock)
        {
            return _campaigns.Values.ToList();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _campaigns.Clear();
            _nextId = 1;
        }
    }
}
