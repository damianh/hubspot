using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace DamianH.HubSpot.MockServer;

public class UniquePropertyConstraintTests
{
    [Fact]
    public async Task Contact_email_is_unique_by_default_and_returns_409_conflict_with_existing_id()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        // Standard contact email property exposes hasUniqueValue: true
        var propMeta = await http.GetFromJsonAsync<JsonElement>("/crm/v3/properties/contacts/email", ct);
        propMeta.GetProperty("hasUniqueValue").GetBoolean().ShouldBeTrue();

        // Create first contact
        var firstResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "alice@example.com", firstname = "Alice" }
        }, ct);
        firstResp.StatusCode.ShouldBe(HttpStatusCode.Created);
        var firstId = (await firstResp.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetString()!;

        // Duplicate create (case-insensitive) returns 409 Conflict with existing ID
        var dupResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "ALICE@example.com", firstname = "Duplicate" }
        }, ct);
        dupResp.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var dupBody = await dupResp.Content.ReadFromJsonAsync<JsonElement>(ct);
        dupBody.GetProperty("category").GetString().ShouldBe("CONFLICT");
        dupBody.GetProperty("message").GetString()!.ShouldContain($"Existing ID: {firstId}");
        dupBody.GetProperty("errors")[0].GetProperty("name").GetString().ShouldBe("email");
        dupBody.GetProperty("errors")[0].GetProperty("error").GetString().ShouldBe("DUPLICATE_VALUE");

        // Self-update keeping the same email succeeds
        var selfUpdateResp = await http.PatchAsJsonAsync($"/crm/v3/objects/contacts/{firstId}", new
        {
            properties = new { email = "alice@example.com", lastname = "Liddell" }
        }, ct);
        selfUpdateResp.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Multiple contacts with omitted or blank email are allowed
        var blank1 = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { firstname = "NoEmail1" }
        }, ct);
        blank1.StatusCode.ShouldBe(HttpStatusCode.Created);
        var secondId = (await blank1.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetString()!;

        var blank2 = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "", firstname = "NoEmail2" }
        }, ct);
        blank2.StatusCode.ShouldBe(HttpStatusCode.Created);

        // Updating another contact to a conflicting email returns 409 Conflict
        var conflictUpdate = await http.PatchAsJsonAsync($"/crm/v3/objects/contacts/{secondId}", new
        {
            properties = new { email = "alice@example.com" }
        }, ct);
        conflictUpdate.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Archiving the original contact releases the unique email for reuse
        var deleteResp = await http.DeleteAsync($"/crm/v3/objects/contacts/{firstId}", ct);
        deleteResp.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var recreated = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "alice@example.com", firstname = "Alice Reborn" }
        }, ct);
        recreated.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Custom_property_with_hasUniqueValue_enforced_across_create_update_batch_upsert_and_snapshots()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        // Create custom unique property on companies
        var propResp = await http.PostAsJsonAsync("/crm/v3/properties/companies", new
        {
            name = "external_id",
            label = "External ID",
            type = "string",
            fieldType = "text",
            groupName = "companyinformation",
            hasUniqueValue = true
        }, ct);
        propResp.StatusCode.ShouldBe(HttpStatusCode.Created);
        var propBody = await propResp.Content.ReadFromJsonAsync<JsonElement>(ct);
        propBody.GetProperty("hasUniqueValue").GetBoolean().ShouldBeTrue();

        // Create initial company
        var createResp = await http.PostAsJsonAsync("/crm/v3/objects/companies", new
        {
            properties = new { name = "Acme", external_id = "EXT-100" }
        }, ct);
        createResp.StatusCode.ShouldBe(HttpStatusCode.Created);
        var firstId = (await createResp.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetString()!;

        // Single create duplicate -> 409
        var dupSingle = await http.PostAsJsonAsync("/crm/v3/objects/companies", new
        {
            properties = new { name = "Acme Clone", external_id = "ext-100" }
        }, ct);
        dupSingle.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Batch create duplicate -> 409
        var dupBatch = await http.PostAsJsonAsync("/crm/v3/objects/companies/batch/create", new
        {
            inputs = new[]
            {
                new { properties = new Dictionary<string, string> { ["name"] = "Batch Dup", ["external_id"] = "EXT-100" } }
            }
        }, ct);
        dupBatch.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Batch upsert updates existing EXT-100 and creates new EXT-200
        var upsertResp = await http.PostAsJsonAsync("/crm/v3/objects/companies/batch/upsert", new
        {
            inputs = new[]
            {
                new
                {
                    id = "EXT-100",
                    idProperty = "external_id",
                    properties = new Dictionary<string, string> { ["name"] = "Acme Updated" }
                },
                new
                {
                    id = "EXT-200",
                    idProperty = "external_id",
                    properties = new Dictionary<string, string> { ["name"] = "Globex" }
                }
            }
        }, ct);
        upsertResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var upsertBody = await upsertResp.Content.ReadFromJsonAsync<JsonElement>(ct);
        var results = upsertBody.GetProperty("results");
        results.GetArrayLength().ShouldBe(2);
        results[0].GetProperty("id").GetString().ShouldBe(firstId);
        results[0].GetProperty("properties").GetProperty("name").GetString().ShouldBe("Acme Updated");
        results[1].GetProperty("properties").GetProperty("external_id").GetString().ShouldBe("EXT-200");

        // Snapshot round-trip preserves hasUniqueValue metadata and constraint enforcement
        var snapshotJson = server.Portal.ExportJson();
        await using var restored = await HubSpotMockServer.StartNew();
        restored.Portal.ImportJson(snapshotJson);
        using var restoredHttp = new HttpClient { BaseAddress = restored.Uri };

        var dupAfterRestore = await restoredHttp.PostAsJsonAsync("/crm/v3/objects/companies", new
        {
            properties = new { name = "Restored Dup", external_id = "EXT-200" }
        }, ct);
        dupAfterRestore.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Custom_schema_property_with_hasUniqueValue_is_enforced()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var schemaResp = await http.PostAsJsonAsync("/crm/v3/schemas", new
        {
            name = "devices",
            labels = new Dictionary<string, string> { ["singular"] = "Device", ["plural"] = "Devices" },
            primaryDisplayProperty = "serial_number",
            properties = new[]
            {
                new
                {
                    name = "serial_number",
                    label = "Serial Number",
                    type = "string",
                    fieldType = "text",
                    hasUniqueValue = true
                }
            }
        }, ct);
        schemaResp.StatusCode.ShouldBe(HttpStatusCode.Created);
        var schemaBody = await schemaResp.Content.ReadFromJsonAsync<JsonElement>(ct);
        schemaBody.GetProperty("properties")
            .EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "serial_number")
            .GetProperty("hasUniqueValue")
            .GetBoolean()
            .ShouldBeTrue();

        var ok = await http.PostAsJsonAsync("/crm/v3/objects/devices", new
        {
            properties = new { serial_number = "SN-001" }
        }, ct);
        ok.StatusCode.ShouldBe(HttpStatusCode.Created);

        var conflict = await http.PostAsJsonAsync("/crm/v3/objects/devices", new
        {
            properties = new { serial_number = "sn-001" }
        }, ct);
        conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Concurrent_creates_with_same_unique_value_allow_exactly_one_winner()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 16).Select(async i =>
        {
            await startGate.Task;
            var resp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
            {
                properties = new { email = "race@example.com", firstname = $"Contender-{i}" }
            }, ct);
            return resp.StatusCode;
        }).ToArray();

        startGate.SetResult();
        var statuses = await Task.WhenAll(tasks);

        statuses.Count(s => s == HttpStatusCode.Created).ShouldBe(1);
        statuses.Count(s => s == HttpStatusCode.Conflict).ShouldBe(15);
        server.Records.GetAll("0-1").Count.ShouldBe(1);
    }
}
