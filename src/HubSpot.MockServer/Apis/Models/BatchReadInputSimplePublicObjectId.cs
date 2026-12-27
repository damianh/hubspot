namespace DamianH.HubSpot.MockServer.Apis.Models;

internal class BatchReadInputSimplePublicObjectId
{
    public required List<SimplePublicObjectId> Inputs { get; set; }
    public List<string>? Properties { get; set; }
    public List<string>? PropertiesWithHistory { get; set; }
    public string? IdProperty { get; set; }
}
