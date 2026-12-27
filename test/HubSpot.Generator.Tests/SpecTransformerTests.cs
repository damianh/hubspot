using System.Text.Json;
using System.Text.Json.Nodes;

namespace DamianH.HubSpot;

public sealed class SpecTransformerTests
{
    private static readonly string[] Members = ["A", "B", "C"];

    [Fact]
    public void Transform_HoistsRepeatedInlineEnumIgnoringDescriptions()
    {
        var spec = Spec("""
            {"components":{"schemas":{
              "Contact":{"type":"object","properties":{
                "language":{"type":"string","enum":["en","de"],"description":"Contact language"}}},
              "Company":{"type":"object","properties":{
                "language":{"type":"string","enum":["en","de"],"description":"Company language"},
                "single":{"type":"string","enum":["x"]}}}}}}
            """);

        var hoisted = SpecTransformer.Transform(spec);

        hoisted.ShouldBe([new HoistedSchema("Language", "enum", 2, 2)]);
        spec["components"]!["schemas"]!["Language"]!["enum"]!.ToJsonString().ShouldBe("""["en","de"]""");
        spec["components"]!["schemas"]!["Contact"]!["properties"]!["language"]!["$ref"]!.GetValue<string>()
            .ShouldBe("#/components/schemas/Language");
        spec["components"]!["schemas"]!["Company"]!["properties"]!["language"]!["description"]!.GetValue<string>()
            .ShouldBe("Company language");
        spec["components"]!["schemas"]!["Company"]!["properties"]!["single"]!["enum"].ShouldNotBeNull();
    }

    [Fact]
    public void Transform_HoistsRepeatedUnionAcrossItemsAndNestedUsesUsingOverrideName()
    {
        var union = """{"oneOf":[{"$ref":"#/components/schemas/A"},{"$ref":"#/components/schemas/B"},{"$ref":"#/components/schemas/C"}]}""";
        var spec = Spec("""
            {"components":{"schemas":{
              "A":{"type":"object","properties":{"inputs":{"type":"array","items":UNION}}},
              "B":{"type":"object","properties":{"inputs":{"type":"array","items":UNION},"defaultExpression":UNION}},
              "C":{"type":"object","properties":{"value":{"type":"string"}}}}}}
            """.Replace("UNION", union, StringComparison.Ordinal));

        var hoisted = SpecTransformer.Transform(spec, new Dictionary<string, string> { ["inputs"] = "PropertyExpression" });

        hoisted.ShouldBe([new HoistedSchema("PropertyExpression", "oneOf", 3, 3)]);
        var schemas = spec["components"]!["schemas"]!.AsObject();
        schemas["PropertyExpression"]!["oneOf"]!.AsArray().Select(member => member!["$ref"]!.GetValue<string>().Split('/')[^1])
            .ShouldBe(Members);
        schemas["B"]!["properties"]!["defaultExpression"]!["$ref"]!.GetValue<string>().ShouldBe("#/components/schemas/PropertyExpression");
        schemas["A"]!["properties"]!["inputs"]!["items"]!["$ref"]!.GetValue<string>().ShouldBe("#/components/schemas/PropertyExpression");
    }

    [Fact]
    public void Transform_PrefixesAmbiguousOrExistingNamesWithOwnerWordPrefix()
    {
        var spec = Spec("""
            {"components":{"schemas":{
              "Status":{"type":"object"},
              "PublicChannelCreate":{"properties":{"type":{"enum":["a","b"]},"status":{"enum":["on","off"]}}},
              "PublicChannelPatch":{"properties":{"type":{"enum":["a","b"]},"status":{"enum":["on","off"]}}},
              "PublicContactInput":{"properties":{"type":{"enum":["x","y"]}}},
              "PublicContactOutput":{"properties":{"type":{"enum":["x","y"]}}}}}}
            """);

        var names = SpecTransformer.Transform(spec).Select(schema => schema.Name).Order(StringComparer.Ordinal);

        names.ShouldBe(["PublicChannelStatus", "PublicChannelType", "PublicContactType"]);
    }

    [Fact]
    public void Transform_HoistsRepeatedParameterEnumsInPaths()
    {
        var spec = Spec("""
            {"paths":{
              "/a":{"get":{"operationId":"getA","parameters":[{"name":"sort","in":"query","schema":{"type":"string","enum":["asc","desc"]}}]}},
              "/b":{"get":{"operationId":"getB","parameters":[{"name":"sort","in":"query","schema":{"type":"string","enum":["asc","desc"]}}]}}}}
            """);

        SpecTransformer.Transform(spec).ShouldBe([new HoistedSchema("Sort", "enum", 2, 2)]);
        spec["paths"]!["/b"]!["get"]!["parameters"]![0]!["schema"]!["$ref"]!.GetValue<string>().ShouldBe("#/components/schemas/Sort");
    }

    [Fact]
    public void Transform_IsDeterministicAndLeavesUniqueSchemasAlone()
    {
        const string json = """
            {"components":{"schemas":{
              "A":{"properties":{"kind":{"enum":["1","2"]},"mode":{"anyOf":[{"type":"string"},{"type":"integer"}]}}},
              "B":{"properties":{"kind":{"enum":["1","2"]},"mode":{"anyOf":[{"type":"string"},{"type":"integer"}]}}},
              "C":{"properties":{"other":{"enum":["z"]}}}}}}
            """;
        var first = Spec(json);
        var second = Spec(json);

        SpecTransformer.Transform(first);
        SpecTransformer.Transform(second);

        first.ToJsonString().ShouldBe(second.ToJsonString());
        first["components"]!["schemas"]!.AsObject().Select(pair => pair.Key).ShouldBe(["A", "B", "C", "Kind", "Mode"], ignoreOrder: true);
        SpecTransformer.Transform(first).ShouldBeEmpty();
    }

    [Fact]
    public async Task RewriteLockDescriptionLocation_ReplacesLocalSpecPathWithCatalogUrl()
    {
        var directory = Directory.CreateTempSubdirectory("hubspot-lock-test-").FullName;
        try
        {
            var spec = Path.Join(directory, "spec.json");
            var output = Path.Join(directory, "out", "client");
            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Join(output, "kiota-lock.json"),
                JsonSerializer.Serialize(new { descriptionLocation = "../../spec.json", kiotaVersion = "1.40.0" }));

            await Generator.RewriteLockDescriptionLocationAsync(output, spec, "https://api.hubspot.com/public/api/spec/1");

            using var lockFile = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Join(output, "kiota-lock.json")));
            lockFile.RootElement.GetProperty("descriptionLocation").GetString().ShouldBe("https://api.hubspot.com/public/api/spec/1");
            lockFile.RootElement.GetProperty("kiotaVersion").GetString().ShouldBe("1.40.0");
            await Should.ThrowAsync<InvalidDataException>(() =>
                Generator.RewriteLockDescriptionLocationAsync(output, spec, "https://api.hubspot.com/public/api/spec/1"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static JsonObject Spec(string json) => JsonNode.Parse(json)!.AsObject();
}
