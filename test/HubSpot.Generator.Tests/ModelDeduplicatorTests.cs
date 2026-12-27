public sealed class ModelDeduplicatorTests : IDisposable
{
    private const string Domain = "DamianH.HubSpot.KiotaClient.V3.CRM";
    private readonly string _root = Path.Join(Path.GetTempPath(), $"hubspot-dedupe-test-{Guid.NewGuid():N}");

    [Fact]
    public void RunDomain_SharesIdenticalModelsAndRewritesReferences()
    {
        foreach (var area in new[] { "Contacts", "Deals" })
        {
            WriteModel(area, "Detail", "public string? Message { get; set; }");
            WriteModel(area, "Error", $"public global::{Domain}.{area}.Models.Detail? Detail {{ get; set; }}");
            WriteBuilder(area);
        }
        WriteModel("Contacts", "Contact", "public string? Email { get; set; }");
        WriteModel("Deals", "Contact", "public string? Phone { get; set; }");
        WriteModel("Tickets", "Detail", "/// <summary>Ticket-specific docs.</summary>\r\n        public string? Message { get; set; }");
        WriteBuilder("Tickets");

        var result = ModelDeduplicator.RunDomain(_root, Domain, ["Contacts", "Deals", "Tickets"]);

        result.ShouldBe(new ModelDeduplicator.Result(2, 5));
        var error = File.ReadAllText(Path.Join(_root, "Models", "Error.cs"));
        error.ShouldContain($"namespace {Domain}.Models");
        error.ShouldContain($"global::{Domain}.Models.Detail? Detail");
        File.ReadAllText(Path.Join(_root, "Models", "Detail.cs")).ShouldNotContain("Ticket-specific");
        File.Exists(Path.Join(_root, "Contacts", "Models", "Contact.cs")).ShouldBeTrue();
        File.Exists(Path.Join(_root, "Deals", "Models", "Contact.cs")).ShouldBeTrue();
        File.Exists(Path.Join(_root, "Contacts", "Models", "Error.cs")).ShouldBeFalse();
        Directory.Exists(Path.Join(_root, "Tickets", "Models")).ShouldBeFalse();

        var builder = File.ReadAllText(Path.Join(_root, "Contacts", "ContactsRequestBuilder.cs"));
        builder.ShouldContain($"global::{Domain}.Models.Error");
        builder.ShouldContain($"global::{Domain}.Contacts.Models.Contact");
        builder.ShouldContain($"using {Domain}.Contacts.Models;");
        File.ReadAllText(Path.Join(_root, "Tickets", "TicketsRequestBuilder.cs")).ShouldNotContain($"using {Domain}.Tickets.Models;");
    }

    [Fact]
    public void RunDomain_KeepsModelsWhoseReferencesAreNotShared()
    {
        WriteModel("Contacts", "Contact", "public string? Email { get; set; }");
        WriteModel("Deals", "Contact", "public string? Phone { get; set; }");
        foreach (var area in new[] { "Contacts", "Deals" })
        {
            WriteModel(area, "Page", $"public global::{Domain}.{area}.Models.Contact? Item {{ get; set; }}");
            WriteModel(area, "Detail", "public string? Message { get; set; }");
        }
        WriteModel("Tickets", "Detail", "public int? Code { get; set; }");

        ModelDeduplicator.RunDomain(_root, Domain, ["Contacts", "Deals", "Tickets"]).ShouldBe(new ModelDeduplicator.Result(0, 0));

        Directory.Exists(Path.Join(_root, "Models")).ShouldBeFalse();
        File.Exists(Path.Join(_root, "Deals", "Models", "Page.cs")).ShouldBeTrue();
    }

    private void WriteModel(string area, string name, string body)
    {
        var dir = Path.Join(_root, area, "Models");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Join(dir, name + ".cs"),
            $"using System;\r\nnamespace {Domain}.{area}.Models\r\n{{\r\n    public partial class {name}\r\n    {{\r\n        {body}\r\n    }}\r\n}}\r\n");
    }

    private void WriteBuilder(string area) =>
        File.WriteAllText(Path.Join(_root, area, $"{area}RequestBuilder.cs"),
            $"using {Domain}.{area}.Models;\r\nusing System;\r\nnamespace {Domain}.{area}\r\n{{\r\n    // global::{Domain}.{area}.Models.Error global::{Domain}.{area}.Models.Contact\r\n}}\r\n");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }
}
