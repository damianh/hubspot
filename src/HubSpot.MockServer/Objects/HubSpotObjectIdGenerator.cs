namespace DamianH.HubSpot.MockServer.Objects;

internal class HubSpotObjectIdGenerator
{
    private int _idCounter;

    public HubSpotObjectId Generate()
    {
        var id = Interlocked.Increment(ref _idCounter) - 1;
        return HubSpotObjectId.From(id);
    }
}
