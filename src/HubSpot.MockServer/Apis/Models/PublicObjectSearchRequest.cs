using System.Text.Json;
using System.Text.Json.Serialization;

namespace DamianH.HubSpot.MockServer.Apis.Models;

internal class PublicObjectSearchRequest
{
    public List<FilterGroup>? FilterGroups { get; set; }
    public List<JsonElement>? Sorts { get; set; }
    public List<string>? Properties { get; set; }
    public string? Query { get; set; }
    public int? Limit { get; set; }
    public string? After { get; set; }
}

internal class FilterGroup
{
    public List<Filter>? Filters { get; set; }
}

internal class Filter
{
    public required string PropertyName { get; set; }
    public string? Operator { get; set; }
    public string? Value { get; set; }
    public string? HighValue { get; set; }
    public List<string>? Values { get; set; }
}

internal class Sort
{
    public required string PropertyName { get; set; }
    public string? Order { get; set; }
    public string? Direction { get; set; }
}
