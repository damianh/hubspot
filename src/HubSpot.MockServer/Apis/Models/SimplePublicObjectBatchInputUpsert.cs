namespace DamianH.HubSpot.MockServer.Apis.Models;

internal class SimplePublicObjectBatchInputUpsert
{
    public string? Id { get; set; }
    public string? IdProperty { get; set; }
    public required Dictionary<string, string> Properties { get; set; }
}
