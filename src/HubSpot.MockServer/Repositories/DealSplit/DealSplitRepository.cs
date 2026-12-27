using System.Globalization;
using DamianH.HubSpot.MockServer.Apis.Models;

namespace DamianH.HubSpot.MockServer.Repositories.DealSplit;

internal class DealSplitRepository(TimeProvider timeProvider)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, SimplePublicObject[]> _splitsByDeal = new();
    private int _nextId;

    public SimplePublicObject[] Read(string dealId)
    {
        lock (_lock)
        {
            return _splitsByDeal.TryGetValue(dealId, out var splits) ? [.. splits] : [];
        }
    }

    public SimplePublicObject[] Replace(string dealId, DealSplitInput[] inputs)
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            var splits = inputs.Select(input => new SimplePublicObject
            {
                Id = (++_nextId).ToString(CultureInfo.InvariantCulture),
                CreatedAt = now,
                UpdatedAt = now,
                Properties = new Dictionary<string, string>
                {
                    ["hubspot_owner_id"] = input.OwnerId.ToString(CultureInfo.InvariantCulture),
                    ["hs_split_percentage"] = input.Percentage.ToString(CultureInfo.InvariantCulture)
                }
            }).ToArray();

            _splitsByDeal[dealId] = splits;
            return [.. splits];
        }
    }
}

internal sealed record DealSplitInput
{
    public required int OwnerId { get; init; }
    public required decimal Percentage { get; init; }
}
