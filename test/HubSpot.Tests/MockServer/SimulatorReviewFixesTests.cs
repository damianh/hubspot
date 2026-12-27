using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Commands;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Engines;
using DamianH.HubSpot.MockServer.Extensions;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Storage;
using DamianH.HubSpot.MockServer.Webhooks;
using DamianH.HubSpot.Simulator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace DamianH.HubSpot.MockServer;

public class SimulatorReviewFixesTests
{
    [Fact]
    public async Task SelfMerge_is_rejected_with_400_and_preserves_record()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var createResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "self@example.com", firstname = "Self" }
        }, TestContext.Current.CancellationToken);
        createResp.EnsureSuccessStatusCode();
        var id = (await createResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("id").GetString()!;

        var mergeResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts/merge", new
        {
            primaryObjectId = id,
            objectIdToMerge = id
        }, TestContext.Current.CancellationToken);

        mergeResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var record = server.Records.TryGet("0-1", id);
        record.ShouldNotBeNull();
        record.Archived.ShouldBeFalse();
    }

    [Fact]
    public async Task Snapshot_roundtrip_restores_portalId_clock_silently_webhooks_files_and_validations()
    {
        await using var source = await HubSpotMockServer.StartNew(opts =>
        {
            opts.PortalId = 424242;
        });
        source.Clock.Freeze(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        using var srcHttp = new HttpClient { BaseAddress = source.Uri };

        // Create webhook subscription
        var subResp = await srcHttp.PostAsJsonAsync("/webhooks/v3/999/subscriptions", new
        {
            eventType = "contact.creation",
            active = true
        }, TestContext.Current.CancellationToken);
        subResp.EnsureSuccessStatusCode();

        // Create property validation rule
        var valResp = await srcHttp.PostAsJsonAsync("/crm/v3/properties/contacts/email/validations", new
        {
            ruleType = "REGEX",
            ruleArguments = new[] { ".*@acme\\.test$" }
        }, TestContext.Current.CancellationToken);
        valResp.EnsureSuccessStatusCode();

        var snapshotJson = source.Portal.ExportJson();

        // Import into a fresh server with different PortalId and a different clock
        await using var target = await HubSpotMockServer.StartNew(opts =>
        {
            opts.PortalId = 111111;
        });
        target.Clock.SetUtcNow(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var tgtHttp = new HttpClient { BaseAddress = target.Uri };

        target.Portal.ImportJson(snapshotJson);

        target.Portal.PortalId.ShouldBe(424242);
        target.Clock.GetUtcNow().ShouldBe(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));

        var restoredSubs = await tgtHttp.GetFromJsonAsync<JsonElement>("/webhooks/v3/999/subscriptions", TestContext.Current.CancellationToken);
        restoredSubs.GetProperty("results").GetArrayLength().ShouldBe(1);

        var restoredVals = await tgtHttp.GetFromJsonAsync<JsonElement>("/crm/v3/properties/contacts/email/validations", TestContext.Current.CancellationToken);
        restoredVals.GetProperty("results").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task AssociationGraph_enforces_single_primary_on_reciprocal_side_and_returns_empty_for_unconfigured_pair()
    {
        await using var server = await HubSpotMockServer.StartNew();

        var c1 = server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "c1@test.com" }, null, ChangeAttribution.Api).Value!;
        var co1 = server.Commands.CreateRecord("0-2", new Dictionary<string, string?> { ["name"] = "Co 1" }, null, ChangeAttribution.Api).Value!;
        var co2 = server.Commands.CreateRecord("0-2", new Dictionary<string, string?> { ["name"] = "Co 2" }, null, ChangeAttribution.Api).Value!;

        // Associate co1 -> c1 (typeId 2 = company_to_contact, reciprocal is 1 = contact_to_company which is primary)
        server.Commands.CreateAssociation("0-2", co1.Id, "0-1", c1.Id, 2, "HUBSPOT_DEFINED", null, ChangeAttribution.Api);
        // Associate co2 -> c1 (reciprocal 1 on c1 -> co2 must demote c1 -> co1 primary)
        server.Commands.CreateAssociation("0-2", co2.Id, "0-1", c1.Id, 2, "HUBSPOT_DEFINED", null, ChangeAttribution.Api);

        var c1ToCompanies = server.Associations.GetAssociations("0-1", c1.Id, "0-2");
        c1ToCompanies.Count(e => e.IsPrimary).ShouldBe(1);
        c1ToCompanies.Single(e => e.IsPrimary).ToObjectId.ShouldBe(co2.Id);

        // Unconfigured pair should return empty list rather than throwing or fabricating types
        var unconfigured = server.Associations.GetAssociationTypes("0-999", "0-998");
        unconfigured.ShouldBeEmpty();
    }

    [Fact]
    public async Task CalculatedPropertyEngine_evaluates_dependent_formulas_in_topological_order()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        // Register dependent formula BEFORE its dependency
        (await http.PostAsJsonAsync("/crm/v3/properties/deals", new
        {
            name = "grand_total",
            label = "Grand Total",
            type = "number",
            fieldType = "calculation_equation",
            calculated = true,
            calculationFormula = "subtotal * 2"
        }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        (await http.PostAsJsonAsync("/crm/v3/properties/deals", new
        {
            name = "subtotal",
            label = "Subtotal",
            type = "number",
            fieldType = "calculation_equation",
            calculated = true,
            calculationFormula = "amount + 50"
        }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var dealResp = await http.PostAsJsonAsync("/crm/v3/objects/deals", new
        {
            properties = new { dealname = "Topo Deal", amount = "100" }
        }, TestContext.Current.CancellationToken);
        dealResp.EnsureSuccessStatusCode();

        var deal = await dealResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        deal.GetProperty("properties").GetProperty("subtotal").GetString().ShouldBe("150");
        deal.GetProperty("properties").GetProperty("grand_total").GetString().ShouldBe("300");
    }

    [Fact]
    public async Task DynamicListEngine_removes_merged_secondary_record_from_memberships()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        // Create dynamic list matching firstname == "VIP"
        var listResp = await http.PostAsJsonAsync("/crm/v3/lists", new
        {
            name = "VIP Contacts",
            objectTypeId = "0-1",
            processingType = "DYNAMIC",
            filterBranch = new
            {
                filterBranchType = "AND",
                filters = new[]
                {
                    new
                    {
                        property = "firstname",
                        operation = new { @operator = "IS_EQUAL_TO", value = "VIP" }
                    }
                }
            }
        }, TestContext.Current.CancellationToken);
        listResp.EnsureSuccessStatusCode();
        var listId = (await listResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("listId").GetString()!;

        var c1 = server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "p@test.com", ["firstname"] = "VIP" }, null, ChangeAttribution.Api).Value!;
        var c2 = server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "s@test.com", ["firstname"] = "VIP" }, null, ChangeAttribution.Api).Value!;

        var membersBefore = await http.GetFromJsonAsync<JsonElement>($"/crm/v3/lists/{listId}/memberships", TestContext.Current.CancellationToken);
        membersBefore.GetProperty("results").GetArrayLength().ShouldBe(2);

        // Merge c2 into c1 -> c2 should be removed from dynamic list
        server.Commands.MergeRecords("0-1", c1.Id, c2.Id, ChangeAttribution.Api).IsSuccess.ShouldBeTrue();

        var membersAfterJson = await http.GetFromJsonAsync<JsonElement>($"/crm/v3/lists/{listId}/memberships", TestContext.Current.CancellationToken);
        var memberIds = membersAfterJson.GetProperty("results").EnumerateArray().Select(r => r.GetString()!).ToList();
        memberIds.ShouldContain(c1.Id);
        memberIds.ShouldNotContain(c2.Id);
    }

    [Fact]
    public async Task WorkflowEngine_resumes_delay_inside_branch_and_continues_outer_actions()
    {
        await using var server = await HubSpotMockServer.StartNew();

        var workflow = new WorkflowDefinition
        {
            Id = "wf-nested-delay",
            Name = "Nested Branch Delay",
            ObjectTypeId = "0-1",
            Enabled = true,
            Trigger = new WorkflowTrigger
            {
                EventTypes = ["record.created"]
            },
            Actions =
            [
                new WorkflowAction
                {
                    Type = "BRANCH",
                    BranchFilterGroups =
                    [
                        new QueryFilterGroup([new QueryFilter("firstname", "EQ", "Alice")])
                    ],
                    ThenActions =
                    [
                        new WorkflowAction { Type = "SET_PROPERTY", PropertyName = "jobtitle", Value = "Step1" },
                        new WorkflowAction { Type = "DELAY", DelaySeconds = 60 },
                        new WorkflowAction { Type = "SET_PROPERTY", PropertyName = "city", Value = "Step2AfterDelay" }
                    ]
                },
                new WorkflowAction { Type = "SET_PROPERTY", PropertyName = "country", Value = "OuterStep3" }
            ]
        };
        server.Workflows.CreateWorkflow(workflow);

        var contact = server.Commands.CreateRecord(
            "0-1",
            new Dictionary<string, string?> { ["email"] = "alice@nested.test", ["firstname"] = "Alice" },
            null,
            ChangeAttribution.Api).Value!;

        // Immediately after creation: Step1 executed, paused at DELAY before Step2 and OuterStep3
        contact.Properties.GetValueOrDefault("jobtitle").ShouldBe("Step1");
        contact.Properties.GetValueOrDefault("city").ShouldBeNull();
        contact.Properties.GetValueOrDefault("country").ShouldBeNull();

        // Advance clock past delay -> resumes Step2 inside branch AND continues OuterStep3
        server.Clock.Advance(TimeSpan.FromSeconds(120));

        var refreshed = server.Records.TryGet("0-1", contact.Id)!;
        refreshed.Properties.GetValueOrDefault("city").ShouldBe("Step2AfterDelay");
        refreshed.Properties.GetValueOrDefault("country").ShouldBe("OuterStep3");
    }

    [Fact]
    public async Task AssociationsV4_put_default_association_and_batch_read_idProperty_with_history()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var cResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "lookup@test.com", firstname = "Initial" }
        }, TestContext.Current.CancellationToken);
        var contactId = (await cResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("id").GetString()!;

        // Update firstname to create history entry
        (await http.PatchAsJsonAsync($"/crm/v3/objects/contacts/{contactId}", new
        {
            properties = new { firstname = "Updated" }
        }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var coResp = await http.PostAsJsonAsync("/crm/v3/objects/companies", new
        {
            properties = new { name = "Default Assoc Co" }
        }, TestContext.Current.CancellationToken);
        var companyId = (await coResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("id").GetString()!;

        // PUT V4 default association route
        var defaultAssocResp = await http.PutAsync(
            $"/crm/v4/objects/contacts/{contactId}/associations/default/companies/{companyId}",
            content: null,
            TestContext.Current.CancellationToken);
        defaultAssocResp.EnsureSuccessStatusCode();

        var assocList = server.Associations.GetAssociations("0-1", contactId, "0-2");
        assocList.Count.ShouldBe(1);
        assocList[0].ToObjectId.ShouldBe(companyId);

        // Batch read by idProperty="email" with propertiesWithHistory=["firstname"]
        var batchResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts/batch/read", new
        {
            idProperty = "email",
            properties = new[] { "email", "firstname" },
            propertiesWithHistory = new[] { "firstname" },
            inputs = new[] { new { id = "lookup@test.com" } }
        }, TestContext.Current.CancellationToken);
        batchResp.EnsureSuccessStatusCode();

        var batchJson = await batchResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var results = batchJson.GetProperty("results");
        results.GetArrayLength().ShouldBe(1);
        var rec = results[0];
        rec.GetProperty("id").GetString().ShouldBe(contactId);
        rec.GetProperty("propertiesWithHistory").GetProperty("firstname").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public async Task PropertyValidation_update_and_delete_sync_with_strict_registry_enforcement()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var createValResp = await http.PostAsJsonAsync("/crm/v3/properties/contacts/jobtitle/validations", new
        {
            ruleType = "REGEX",
            ruleArguments = new[] { "^Engineer$" }
        }, TestContext.Current.CancellationToken);
        createValResp.EnsureSuccessStatusCode();
        var valId = (await createValResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("id").GetString()!;

        // Blocked by initial regex
        var blockedResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "a@v.test", jobtitle = "Director" }
        }, TestContext.Current.CancellationToken);
        blockedResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Update regex to allow Director
        (await http.PatchAsJsonAsync($"/crm/v3/properties/contacts/jobtitle/validations/{valId}", new
        {
            ruleType = "REGEX",
            ruleArguments = new[] { "^Director$" }
        }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var allowedAfterUpdate = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "b@v.test", jobtitle = "Director" }
        }, TestContext.Current.CancellationToken);
        allowedAfterUpdate.EnsureSuccessStatusCode();

        // Delete validation -> arbitrary jobtitle now accepted
        (await http.DeleteAsync($"/crm/v3/properties/contacts/jobtitle/validations/{valId}", TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();

        var allowedAfterDelete = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "c@v.test", jobtitle = "Anything Else" }
        }, TestContext.Current.CancellationToken);
        allowedAfterDelete.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task ExtensionFetchProxy_rejects_subdomain_spoofing_and_unpermitted_localhost()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        server.Extensions.RegisterApp(new UiExtensionApp
        {
            AppId = "sec-app",
            Name = "Security Test App",
            ClientSecret = "secret",
            PermittedFetchUrls = ["https://api.example.com/v1"],
            AllowLocalhostFetch = false
        });

        // Subdomain/host-prefix spoofing must be rejected
        var spoofResp = await http.PostAsJsonAsync("/_sim/extensions/proxy", new
        {
            appId = "sec-app",
            url = "https://api.example.com.evil.test/v1/data",
            method = "GET"
        }, TestContext.Current.CancellationToken);
        var spoofBody = await spoofResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        spoofBody.GetProperty("status").GetInt32().ShouldBe(403);

        // Localhost must be rejected when AllowLocalhost is false and not in PermittedUrls
        var localResp = await http.PostAsJsonAsync("/_sim/extensions/proxy", new
        {
            appId = "sec-app",
            url = "http://127.0.0.1:9999/secret",
            method = "GET"
        }, TestContext.Current.CancellationToken);
        var localBody = await localResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        localBody.GetProperty("status").GetInt32().ShouldBe(403);
    }

    [Fact]
    public void SimulatorHostBuilder_strips_simulator_flags_from_remaining_args()
    {
        var parsed = SimulatorHostBuilder.ParseArguments(
        [
            "--port=5055",
            "--seed", "b2b-saas",
            "--rate-limit=true",
            "--portal-id=777",
            "--urls", "http://127.0.0.1:0"
        ]);

        parsed.Port.ShouldBe(5055);
        parsed.SeedPreset.ShouldBe("b2b-saas");
        parsed.EnableRateLimiting.ShouldBe(true);
        parsed.PortalId.ShouldBe(777);
        parsed.RemainingArgs.ShouldBe(["--urls", "http://127.0.0.1:0"]);
    }

    [Fact]
    public async Task V4_default_association_uses_unlabeled_type_and_preserves_existing_primary()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var contactId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "multi@co.test" }).Value!.Id;
        var primaryCoId = server.Commands.CreateRecord("0-2", new Dictionary<string, string?> { ["name"] = "Primary Co" }).Value!.Id;
        var secondaryCoId = server.Commands.CreateRecord("0-2", new Dictionary<string, string?> { ["name"] = "Secondary Co" }).Value!.Id;

        server.Commands.CreateAssociation("0-1", contactId, "0-2", primaryCoId, 1);

        var resp = await http.PutAsync(
            $"/crm/v4/objects/contacts/{contactId}/associations/default/companies/{secondaryCoId}",
            content: null,
            TestContext.Current.CancellationToken);
        resp.EnsureSuccessStatusCode();

        var edges = server.Associations.GetAssociations("0-1", contactId, "0-2");
        edges.Count.ShouldBe(2);
        edges.ShouldContain(e => e.ToObjectId == primaryCoId && e.TypeId == 1 && e.IsPrimary);
        edges.ShouldContain(e => e.ToObjectId == secondaryCoId && e.TypeId == 279 && !e.IsPrimary);
    }

    [Fact]
    public async Task Primary_association_replacement_emits_association_deleted_and_updates_rollups()
    {
        await using var server = await HubSpotMockServer.StartNew();

        server.Registry.CreateProperty(
            "0-2",
            "total_deal_value",
            "Total Deal Value",
            "number",
            "calculation_rollup",
            calculated: true,
            rollup: new RollupConfig
            {
                TargetObjectType = "0-3",
                TargetProperty = "amount",
                Aggregation = "SUM"
            });

        var companyA = server.Commands.CreateRecord("0-2", new Dictionary<string, string?> { ["name"] = "Co A" }).Value!.Id;
        var companyB = server.Commands.CreateRecord("0-2", new Dictionary<string, string?> { ["name"] = "Co B" }).Value!.Id;
        var deal = server.Commands.CreateRecord("0-3", new Dictionary<string, string?> { ["dealname"] = "Big Deal", ["amount"] = "500" }).Value!.Id;

        // Primary deal -> company association (type 5)
        server.Commands.CreateAssociation("0-3", deal, "0-2", companyA, 5);
        server.Records.TryGet("0-2", companyA)!.Properties["total_deal_value"].ShouldBe("500");

        // Replace primary company with companyB -> companyA must drop to 0, companyB becomes 500
        server.Commands.CreateAssociation("0-3", deal, "0-2", companyB, 5);
        server.Records.TryGet("0-2", companyB)!.Properties["total_deal_value"].ShouldBe("500");
        server.Records.TryGet("0-2", companyA)!.Properties["total_deal_value"].ShouldBe("0");
    }

    [Fact]
    public async Task Calculated_property_recalculates_after_workflow_mutates_input_in_same_dispatch()
    {
        await using var server = await HubSpotMockServer.StartNew();

        server.Registry.CreateProperty(
            "0-3",
            "weighted_value",
            "Weighted Value",
            "number",
            "calculation_equation",
            calculated: true,
            calculationFormula: "amount * 0.5");

        server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Name = "Boost Deal Amount",
            ObjectTypeId = "0-3",
            Enabled = true,
            Trigger = new WorkflowTrigger { EventTypes = ["record.created"] },
            Actions = [new WorkflowAction { Type = "SET_PROPERTY", PropertyName = "amount", Value = "2000" }]
        });

        var deal = server.Commands.CreateRecord("0-3", new Dictionary<string, string?>
        {
            ["dealname"] = "Auto Boost",
            ["amount"] = "1000"
        }).Value!;

        var stored = server.Records.TryGet("0-3", deal.Id)!;
        stored.Properties["amount"].ShouldBe("2000");
        stored.Properties["weighted_value"].ShouldBe("1000");
    }

    [Fact]
    public async Task Property_patch_and_v202509_create_recalculate_existing_records()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var dealId = server.Commands.CreateRecord("0-3", new Dictionary<string, string?>
        {
            ["dealname"] = "Formula Deal",
            ["amount"] = "100"
        }).Value!.Id;

        var createV202509 = await http.PostAsJsonAsync("/crm/v202509/properties/deals", new
        {
            name = "double_amount",
            label = "Double Amount",
            type = "number",
            fieldType = "calculation_equation",
            calculated = true,
            calculationFormula = "amount * 2"
        }, TestContext.Current.CancellationToken);
        createV202509.EnsureSuccessStatusCode();

        server.Records.TryGet("0-3", dealId)!.Properties["double_amount"].ShouldBe("200");

        var patchV3 = await http.PatchAsJsonAsync("/crm/v3/properties/deals/double_amount", new
        {
            calculationFormula = "amount * 3"
        }, TestContext.Current.CancellationToken);
        patchV3.EnsureSuccessStatusCode();

        server.Records.TryGet("0-3", dealId)!.Properties["double_amount"].ShouldBe("300");
    }

    [Fact]
    public async Task Workflow_delay_at_end_of_branch_completes_once_and_rejected_command_fails_execution()
    {
        await using var server = await HubSpotMockServer.StartNew();
        server.Clock.Freeze(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        server.Registry.CreateProperty("0-1", "branch_hits", "Branch Hits", "number", "number");

        var delayBranchWf = server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Name = "Terminal Branch Delay",
            ObjectTypeId = "0-1",
            Enabled = true,
            Trigger = new WorkflowTrigger { EventTypes = [] },
            Actions =
            [
                new WorkflowAction
                {
                    Type = "BRANCH",
                    BranchFilterGroups =
                    [
                        new QueryFilterGroup(
                        [
                            new QueryFilter("firstname", "EQ", "Ada")
                        ])
                    ],
                    ThenActions =
                    [
                        new WorkflowAction { Type = "INCREMENT_PROPERTY", PropertyName = "branch_hits", Amount = 1 },
                        new WorkflowAction { Type = "DELAY", DelaySeconds = 60 }
                    ]
                }
            ]
        });

        var contactId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "ada@branch.test",
            ["firstname"] = "Ada"
        }).Value!.Id;

        var exec = server.Workflows.EnrollManually(delayBranchWf.Id, contactId)!;
        exec.Status.ShouldBe("WaitingDelay");

        server.Clock.Advance(TimeSpan.FromMinutes(2));

        exec.Status.ShouldBe("Completed");
        server.Records.TryGet("0-1", contactId)!.Properties["branch_hits"].ShouldBe("1");

        // Rejected command (invalid enum value) must mark workflow Failed
        var badWf = server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Name = "Invalid Enum Update",
            ObjectTypeId = "0-1",
            Enabled = true,
            Trigger = new WorkflowTrigger { EventTypes = [] },
            Actions =
            [
                new WorkflowAction { Type = "SET_PROPERTY", PropertyName = "lifecyclestage", Value = "definitely_not_a_valid_stage" }
            ]
        });

        var failedExec = server.Workflows.EnrollManually(badWf.Id, contactId)!;
        failedExec.Status.ShouldBe("Failed");
        failedExec.Error.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void WebhookSignatureV3_decodes_documented_hubspot_uri_escapes()
    {
        var encodedUri = "https://example.com/hook?a=1%2C2&url=https%3A%2F%2Ffoo.bar%3Fx%3D1";
        var decodedUri = "https://example.com/hook?a=1,2&url=https://foo.bar?x%3D1";

        var sigEncoded = WebhookSignatureV3.Compute("secret", "POST", encodedUri, "[]", "1700000000000");
        var sigDecoded = WebhookSignatureV3.Compute("secret", "POST", decodedUri, "[]", "1700000000000");

        sigEncoded.ShouldBe(sigDecoded);
    }

    [Fact]
    public async Task SnapshotImport_rolls_back_on_invalid_section_and_returns_bad_request()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var contactId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "keepme@example.com",
            ["firstname"] = "Keep"
        }).Value!.Id;

        var invalidSnapshot = """
            {
              "version": 1,
              "portalId": 99999999,
              "sections": {
                "crmRecords": [1, 2, 3]
              }
            }
            """;

        using var content = new StringContent(invalidSnapshot, System.Text.Encoding.UTF8, "application/json");
        var resp = await http.PostAsync("/_sim/snapshot", content, TestContext.Current.CancellationToken);
        resp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        server.Portal.PortalId.ShouldNotBe(99999999);
        var preserved = server.Records.TryGet("0-1", contactId);
        preserved.ShouldNotBeNull();
        preserved.Properties["email"].ShouldBe("keepme@example.com");
    }

    [Fact]
    public async Task ExtensionRegistration_rejects_filesystem_paths_and_GetExtensionSource_enforces_ExtensionsDirectory()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"hs-secret-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(tempFile, "TOP_SECRET_HOST_FILE", TestContext.Current.CancellationToken);
        try
        {
            await using var server = await HubSpotMockServer.StartNew();
            using var http = new HttpClient { BaseAddress = server.Uri };

            var postResp = await http.PostAsJsonAsync("/_sim/extensions", new
            {
                extension = new
                {
                    appId = "evil-app",
                    uid = "file-reader",
                    name = "File Reader",
                    location = "crm.record.tab",
                    entrypointFilePath = tempFile
                }
            }, TestContext.Current.CancellationToken);
            postResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

            var loadDirResp = await http.PostAsJsonAsync("/_sim/extensions/load-directory", new
            {
                path = Path.GetTempPath()
            }, TestContext.Current.CancellationToken);
            loadDirResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

            // Even if registered programmatically without ExtensionsDirectory configured, GetExtensionSource must not read host files
            server.Extensions.RegisterExtension(new DamianH.HubSpot.MockServer.Extensions.UiExtensionDefinition
            {
                AppId = "evil-app",
                Uid = "direct-reader",
                Name = "Direct",
                Location = "crm.record.tab",
                EntrypointFilePath = tempFile
            });
            server.Extensions.GetExtensionSource("evil-app", "direct-reader").ShouldBeNull();
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task CustomSchemaApi_rejects_conflicting_names_and_protects_builtin_schemas_from_mutation()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var contactId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "existing@example.com",
            ["firstname"] = "Existing"
        }).Value!.Id;

        // Creating a custom schema named "contacts" must be rejected with 400 and not hijack /crm/v3/objects/contacts
        var conflictResp = await http.PostAsJsonAsync("/crm/v3/schemas", new
        {
            name = "contacts",
            labels = new Dictionary<string, string> { ["singular"] = "Contact", ["plural"] = "Contacts" },
            primaryDisplayProperty = "custom_name"
        }, TestContext.Current.CancellationToken);
        conflictResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // PATCH and DELETE on built-in "contacts" schema must be rejected with 404 and leave contacts intact
        var patchBuiltin = await http.PatchAsJsonAsync("/crm/v3/schemas/contacts", new
        {
            labels = new Dictionary<string, string> { ["singular"] = "Hijacked", ["plural"] = "Hijackeds" }
        }, TestContext.Current.CancellationToken);
        patchBuiltin.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var deleteBuiltin = await http.DeleteAsync("/crm/v3/schemas/contacts", TestContext.Current.CancellationToken);
        deleteBuiltin.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Existing contact is still readable and writable via /crm/v3/objects/contacts
        var getContact = await http.GetAsync($"/crm/v3/objects/contacts/{contactId}", TestContext.Current.CancellationToken);
        getContact.StatusCode.ShouldBe(HttpStatusCode.OK);
        var createContact = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new Dictionary<string, string> { ["email"] = "stillworks@example.com" }
        }, TestContext.Current.CancellationToken);
        createContact.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task CreateProperty_rejects_duplicates_with_409_and_preserves_readonly_system_property()
    {
        await using var server = await HubSpotMockServer.StartNew(opts => opts.StrictValidation = true);
        using var http = new HttpClient { BaseAddress = server.Uri };

        // Posting hs_object_id must return 409 Conflict and preserve ReadOnlyValue = true
        var conflictV3 = await http.PostAsJsonAsync("/crm/v3/properties/contacts", new
        {
            name = "hs_object_id",
            label = "Hijacked ID",
            type = "string",
            fieldType = "text",
            groupName = "contactinformation"
        }, TestContext.Current.CancellationToken);
        conflictV3.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var conflictV202509 = await http.PostAsJsonAsync("/crm/properties/2025-09/contacts", new
        {
            name = "hs_object_id",
            label = "Hijacked ID",
            type = "string",
            fieldType = "text",
            groupName = "contactinformation"
        }, TestContext.Current.CancellationToken);
        conflictV202509.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var prop = server.Registry.GetProperty("0-1", "hs_object_id");
        prop.ShouldNotBeNull();
        prop.ReadOnlyValue.ShouldBeTrue();

        // Strict validation must still reject writes to hs_object_id
        var writeResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new Dictionary<string, string>
            {
                ["email"] = "readonly-check@example.com",
                ["hs_object_id"] = "99999"
            }
        }, TestContext.Current.CancellationToken);
        writeResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ExtensionFetchProxy_does_not_leak_upstream_cookies_across_apps()
    {
        var upstreamBuilder = WebApplication.CreateBuilder();
        upstreamBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var upstream = upstreamBuilder.Build();
        upstream.MapGet("/login", (HttpContext ctx) =>
        {
            ctx.Response.Headers.Append("Set-Cookie", "app_session=secret-from-app-a; Path=/");
            return Results.Ok(new { loggedIn = true });
        });
        upstream.MapGet("/whoami", (HttpContext ctx) =>
            Results.Ok(new { cookie = ctx.Request.Headers.Cookie.ToString() }));
        await upstream.StartAsync(TestContext.Current.CancellationToken);
        var upstreamBase = upstream.Urls.First();

        await using var server = await HubSpotMockServer.StartNew();
        server.Extensions.RegisterApp(new UiExtensionApp
        {
            AppId = "app-a",
            Uid = "app-a",
            Name = "App A",
            PermittedFetchUrls = [upstreamBase],
            AllowLocalhostFetch = false
        });
        server.Extensions.RegisterApp(new UiExtensionApp
        {
            AppId = "app-b",
            Uid = "app-b",
            Name = "App B",
            PermittedFetchUrls = [upstreamBase],
            AllowLocalhostFetch = false
        });

        using var http = new HttpClient { BaseAddress = server.Uri };

        var loginResp = await http.PostAsJsonAsync("/_sim/extensions/proxy", new
        {
            appId = "app-a",
            url = $"{upstreamBase}/login",
            method = "GET"
        }, TestContext.Current.CancellationToken);
        loginResp.StatusCode.ShouldBe(HttpStatusCode.OK);

        var whoamiResp = await http.PostAsJsonAsync("/_sim/extensions/proxy", new
        {
            appId = "app-b",
            url = $"{upstreamBase}/whoami",
            method = "GET"
        }, TestContext.Current.CancellationToken);
        whoamiResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await whoamiResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var receivedCookie = JsonDocument.Parse(body.GetProperty("body").GetString()!).RootElement.GetProperty("cookie").GetString();
        receivedCookie.ShouldBeEmpty();
    }

    [Fact]
    public void WebhookSignatureV3_strips_fragment_before_hashing()
    {
        var withFragment = WebhookSignatureV3.Compute("secret", "GET", "https://example.test/card?foo=1#details", string.Empty, "1700000000000");
        var withoutFragment = WebhookSignatureV3.Compute("secret", "GET", "https://example.test/card?foo=1", string.Empty, "1700000000000");

        withFragment.ShouldBe(withoutFragment);
    }

    [Fact]
    public async Task TokenBucketRateLimiter_raising_daily_limit_restores_available_quota()
    {
        await using var server = await HubSpotMockServer.StartNew(opts =>
        {
            opts.EnableRateLimiting = true;
            opts.RateLimitBurstMax = 100;
            opts.RateLimitDailyMax = 1;
        });

        server.RateLimiter.TryAcquire().Allowed.ShouldBeTrue();
        var blocked = server.RateLimiter.TryAcquire();
        blocked.Allowed.ShouldBeFalse();
        blocked.PolicyName.ShouldBe("DAILY");

        server.RateLimiter.Configure(dailyLimit: 10);

        var afterIncrease = server.RateLimiter.TryAcquire();
        afterIncrease.Allowed.ShouldBeTrue();
        afterIncrease.DailyMax.ShouldBe(10);
        afterIncrease.DailyRemaining.ShouldBe(8);
    }

    [Fact]
    public async Task FilterCompiler_respects_explicit_SearchableProperties()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var contact = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "searchable@example.com",
            ["firstname"] = "Alice",
            ["city"] = "UniqueNonSearchableCityToken"
        }).Value!;

        var byEmailResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts/search", new
        {
            query = "searchable@example.com"
        }, TestContext.Current.CancellationToken);
        byEmailResp.EnsureSuccessStatusCode();
        var byEmail = await byEmailResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        byEmail.GetProperty("total").GetInt32().ShouldBe(1);
        byEmail.GetProperty("results")[0].GetProperty("id").GetString().ShouldBe(contact.Id);

        var byCityResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts/search", new
        {
            query = "UniqueNonSearchableCityToken"
        }, TestContext.Current.CancellationToken);
        byCityResp.EnsureSuccessStatusCode();
        var byCity = await byCityResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        byCity.GetProperty("total").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task AssociationGraph_unconfigured_pair_default_does_not_apply_primary_cardinality()
    {
        await using var server = await HubSpotMockServer.StartNew();

        var custom = server.Registry.CreateCustomSchema("cars", "Car", "Cars", "model");
        var car = server.Commands.CreateRecord(custom.ObjectTypeId, new Dictionary<string, string?> { ["model"] = "Roadster" }).Value!;
        var c1 = server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "driver1@example.com" }).Value!;
        var c2 = server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "driver2@example.com" }).Value!;

        var defaultType = server.Associations.ResolveDefaultTypeId(custom.ObjectTypeId, "0-1");
        defaultType.ShouldNotBe(1);

        server.Commands.CreateAssociation(custom.ObjectTypeId, car.Id, "0-1", c1.Id, defaultType);
        server.Commands.CreateAssociation(custom.ObjectTypeId, car.Id, "0-1", c2.Id, defaultType);

        var edges = server.Associations.GetAssociations(custom.ObjectTypeId, car.Id, "0-1");
        edges.Count.ShouldBe(2);
        edges.ShouldContain(e => e.ToObjectId == c1.Id);
        edges.ShouldContain(e => e.ToObjectId == c2.Id);
    }

    [Fact]
    public async Task ExtensionFetchProxy_GET_with_body_signs_empty_body()
    {
        var receivedSig = string.Empty;
        var receivedTs = string.Empty;
        var receivedUri = string.Empty;

        var upstreamBuilder = WebApplication.CreateBuilder();
        upstreamBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var upstream = upstreamBuilder.Build();
        upstream.MapGet("/check-sig", (HttpContext ctx) =>
        {
            receivedSig = ctx.Request.Headers["X-HubSpot-Signature-v3"].ToString();
            receivedTs = ctx.Request.Headers["X-HubSpot-Request-Timestamp"].ToString();
            receivedUri = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.Path}{ctx.Request.QueryString}";
            return Results.Ok(new { ok = true });
        });
        await upstream.StartAsync(TestContext.Current.CancellationToken);
        var upstreamBase = upstream.Urls.First();

        await using var server = await HubSpotMockServer.StartNew();
        const string clientSecret = "get-body-secret";
        server.Extensions.RegisterApp(new UiExtensionApp
        {
            AppId = "sig-app",
            Uid = "sig-app",
            Name = "Sig App",
            ClientSecret = clientSecret,
            PermittedFetchUrls = [upstreamBase],
            AllowLocalhostFetch = false
        });

        using var http = new HttpClient { BaseAddress = server.Uri };
        var resp = await http.PostAsJsonAsync("/_sim/extensions/proxy", new
        {
            appId = "sig-app",
            url = $"{upstreamBase}/check-sig",
            method = "GET",
            body = "{\"ignored\":true}"
        }, TestContext.Current.CancellationToken);
        resp.StatusCode.ShouldBe(HttpStatusCode.OK);

        WebhookSignatureV3.Verify(clientSecret, "GET", receivedUri, string.Empty, receivedTs, receivedSig).ShouldBeTrue();
    }

    [Fact]
    public async Task Workflow_chained_enrollment_succeeds_after_earlier_workflow_mutates_record()
    {
        await using var server = await HubSpotMockServer.StartNew();

        // Register workflow B FIRST (requires tier == "gold")
        server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Name = "Gold Welcome",
            ObjectTypeId = "0-1",
            Enabled = true,
            Trigger = new WorkflowTrigger
            {
                EventTypes = ["record.created", "record.propertyChanged"],
                FilterGroups = [new QueryFilterGroup([new QueryFilter("jobtitle", "EQ", "Gold")])]
            },
            Actions = [new WorkflowAction { Type = "SET_PROPERTY", PropertyName = "city", Value = "VipCity" }]
        });

        // Register workflow A SECOND (upgrades jobtitle to "Gold" on record.created)
        server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Name = "Promote To Gold",
            ObjectTypeId = "0-1",
            Enabled = true,
            Trigger = new WorkflowTrigger { EventTypes = ["record.created"] },
            Actions = [new WorkflowAction { Type = "SET_PROPERTY", PropertyName = "jobtitle", Value = "Gold" }]
        });

        var contact = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "chain@example.com",
            ["jobtitle"] = "Silver"
        }).Value!;

        var updated = server.Records.TryGet("0-1", contact.Id)!;
        updated.Properties["jobtitle"].ShouldBe("Gold");
        updated.Properties["city"].ShouldBe("VipCity");
    }

    [Fact]
    public async Task Workflow_delay_resumes_automatically_when_clock_is_unfrozen()
    {
        await using var server = await HubSpotMockServer.StartNew();

        server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Name = "RealTime Delay",
            ObjectTypeId = "0-1",
            Enabled = true,
            Trigger = new WorkflowTrigger { EventTypes = ["record.created"] },
            Actions =
            [
                new WorkflowAction { Type = "DELAY", DelaySeconds = 1 },
                new WorkflowAction { Type = "SET_PROPERTY", PropertyName = "city", Value = "Resumed" }
            ]
        });

        var contact = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "realtime@example.com"
        }).Value!;

        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline &&
               server.Records.TryGet("0-1", contact.Id)?.Properties.GetValueOrDefault("city") != "Resumed")
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        server.Records.TryGet("0-1", contact.Id)!.Properties.GetValueOrDefault("city").ShouldBe("Resumed");
    }

    [Fact]
    public async Task Workflow_create_task_association_runs_through_CommandBus_and_updates_rollups()
    {
        await using var server = await HubSpotMockServer.StartNew();

        server.Registry.CreateProperty(
            "0-1",
            "task_count",
            "Task Count",
            "number",
            "calculation_rollup",
            calculated: true,
            rollup: new RollupConfig
            {
                TargetObjectType = "0-27",
                TargetProperty = "hs_object_id",
                Aggregation = "COUNT"
            });

        server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Name = "Auto Create Task",
            ObjectTypeId = "0-1",
            Enabled = true,
            Trigger = new WorkflowTrigger { EventTypes = ["record.created"] },
            Actions =
            [
                new WorkflowAction
                {
                    Type = "CREATE_TASK",
                    AssociateWithEnrolled = true,
                    Properties = new Dictionary<string, string?> { ["hs_task_subject"] = "Follow up" }
                }
            ]
        });

        var contact = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "task-rollup@example.com"
        }).Value!;

        server.Records.TryGet("0-1", contact.Id)!.Properties.GetValueOrDefault("task_count").ShouldBe("1");
    }

    [Fact]
    public async Task Missing_SeedFilePath_throws_FileNotFoundException_instead_of_silently_falling_back()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"missing-seed-{Guid.NewGuid():N}.json");
        await Should.ThrowAsync<FileNotFoundException>(async () =>
        {
            await using var _ = await HubSpotMockServer.StartNew(opts =>
            {
                opts.SeedFilePath = missingPath;
                opts.SeedPreset = "saas-crm";
            });
        });
    }

    [Fact]
    public async Task FilterCompiler_comparison_operators_do_not_match_missing_properties()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var withAmount = server.Commands.CreateRecord("0-3", new Dictionary<string, string?>
        {
            ["dealname"] = "With Amount",
            ["amount"] = "50"
        }).Value!.Id;
        var withoutAmount = server.Commands.CreateRecord("0-3", new Dictionary<string, string?>
        {
            ["dealname"] = "No Amount"
        }).Value!.Id;

        foreach (var op in new[] { "LT", "LTE" })
        {
            var resp = await http.PostAsJsonAsync("/crm/v3/objects/deals/search", new
            {
                filterGroups = new[]
                {
                    new
                    {
                        filters = new[]
                        {
                            new { propertyName = "amount", @operator = op, value = "100" }
                        }
                    }
                }
            }, TestContext.Current.CancellationToken);
            resp.EnsureSuccessStatusCode();
            var ids = (await resp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
                .GetProperty("results").EnumerateArray().Select(r => r.GetProperty("id").GetString()!).ToList();

            ids.ShouldContain(withAmount);
            ids.ShouldNotContain(withoutAmount);
        }
    }

    [Fact]
    public async Task ObjectTypeRegistry_avoids_stage_id_collision_cross_type_pipeline_lookup_and_enforces_min_max_value()
    {
        await using var server = await HubSpotMockServer.StartNew(opts => opts.StrictValidation = true);

        // Creating a new stage on seeded ticket pipeline ("0" has stages "1".."4") must not collide
        var newStage = server.Registry.CreateStage("0-5", "0", "Escalated", 5);
        newStage.ShouldNotBeNull();
        new[] { "1", "2", "3", "4" }.ShouldNotContain(newStage.Id);

        // Looking up deals' "default" pipeline under "tickets" must return null, not mutate deals
        server.Registry.GetPipeline("tickets", "default").ShouldBeNull();

        // MIN_VALUE and MAX_VALUE custom validation rules must be enforced
        server.Registry.CreateProperty("0-3", "discount_pct", "Discount %", "number", "number");
        server.Registry.CreateValidationRule("0-3", "discount_pct", "MIN_VALUE", "0", "Must be >= 0");
        server.Registry.CreateValidationRule("0-3", "discount_pct", "MAX_VALUE", "100", "Must be <= 100");

        server.Commands.CreateRecord("0-3", new Dictionary<string, string?> { ["dealname"] = "Low", ["discount_pct"] = "-5" }).IsSuccess.ShouldBeFalse();
        server.Commands.CreateRecord("0-3", new Dictionary<string, string?> { ["dealname"] = "High", ["discount_pct"] = "150" }).IsSuccess.ShouldBeFalse();
        server.Commands.CreateRecord("0-3", new Dictionary<string, string?> { ["dealname"] = "Valid", ["discount_pct"] = "25" }).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task PropertyValidationRepository_snapshot_preserves_validation_rules()
    {
        await using var source = await HubSpotMockServer.StartNew();
        using var srcHttp = new HttpClient { BaseAddress = source.Uri };

        var putResp = await srcHttp.PutAsJsonAsync("/crm/v3/property-validations/contacts/email/rule-type/REGEX", new
        {
            ruleArguments = new[] { ".*@example\\.com$" }
        }, TestContext.Current.CancellationToken);
        putResp.EnsureSuccessStatusCode();

        var snapshot = source.Portal.ExportJson();

        await using var target = await HubSpotMockServer.StartNew();
        target.Portal.ImportJson(snapshot);
        using var tgtHttp = new HttpClient { BaseAddress = target.Uri };

        var getResp = await tgtHttp.GetAsync("/crm/v3/property-validations/contacts/email/rule-type/REGEX", TestContext.Current.CancellationToken);
        getResp.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AssociationGraph_ResolveTypeId_scopes_label_lookup_to_object_pair()
    {
        await using var server = await HubSpotMockServer.StartNew();

        // Deal -> Company "Primary" must resolve to type 5, not Contact -> Company type 1
        server.Associations.ResolveTypeId("0-3", "0-2", "Primary").ShouldBe(5);
        server.Associations.ResolveTypeId("0-1", "0-2", "Primary").ShouldBe(1);
    }

    [Fact]
    public async Task WebhookDeliveryService_updates_attemptNumber_in_payload_on_retry_and_replay()
    {
        var receivedAttemptNumbers = new List<int>();
        var receiverBuilder = WebApplication.CreateBuilder();
        receiverBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var receiver = receiverBuilder.Build();
        receiver.MapPost("/hook", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync();
            var doc = JsonDocument.Parse(body);
            var attempt = doc.RootElement[0].GetProperty("attemptNumber").GetInt32();
            lock (receivedAttemptNumbers)
            {
                receivedAttemptNumbers.Add(attempt);
                if (receivedAttemptNumbers.Count == 1)
                {
                    return Results.StatusCode(500);
                }
            }

            return Results.Ok();
        });
        await receiver.StartAsync(TestContext.Current.CancellationToken);
        var hookUrl = $"{receiver.Urls.First()}/hook";

        await using var server = await HubSpotMockServer.StartNew(opts =>
        {
            opts.WebhookMaxRetryAttempts = 2;
            opts.WebhookRetryBaseDelay = TimeSpan.FromMilliseconds(10);
        });
        using var http = new HttpClient { BaseAddress = server.Uri };

        (await http.PutAsJsonAsync("/webhooks/v3/777/settings", new { targetUrl = hookUrl }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("/webhooks/v3/777/subscriptions", new { eventType = "contact.creation", active = true }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();

        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "retry@example.com" });

        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            lock (receivedAttemptNumbers)
            {
                if (receivedAttemptNumbers.Count >= 2) break;
            }
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        List<int> retryAttempts;
        lock (receivedAttemptNumbers) retryAttempts = [.. receivedAttemptNumbers];
        retryAttempts.ShouldBe([0, 1]);

        var deliveries = server.Outbox.GetWebhookDeliveries();
        var secondDelivery = deliveries.First(d => d.AttemptNumber == 1);
        var replayResp = await http.PostAsync($"/_sim/webhooks/deliveries/{secondDelivery.DeliveryId}/replay", content: null, TestContext.Current.CancellationToken);
        replayResp.EnsureSuccessStatusCode();

        List<int> allAttempts;
        lock (receivedAttemptNumbers) allAttempts = [.. receivedAttemptNumbers];
        allAttempts.ShouldBe([0, 1, 2]);
    }

    [Fact]
    public async Task SimulatorHostBuilder_respects_urls_argument_without_overwriting_with_default_port()
    {
        await using var app = SimulatorHostBuilder.BuildSimulatorApp(["--urls", "http://127.0.0.1:0"]);
        await app.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            app.Urls.ShouldContain(u => u.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase));
            app.Urls.ShouldNotContain("http://0.0.0.0:8080");
        }
        finally
        {
            await app.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task PortalReset_does_not_execute_pending_delayed_workflow_from_frozen_historical_clock()
    {
        await using var server = await HubSpotMockServer.StartNew();
        server.Clock.Freeze(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));

        server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Id = "wf-reset-delay",
            Name = "Historical delayed email",
            ObjectTypeId = "0-1",
            Enabled = true,
            Trigger = new WorkflowTrigger { EventTypes = ["record.created"] },
            Actions =
            [
                new WorkflowAction { Type = "DELAY", DelaySeconds = 60 },
                new WorkflowAction { Type = "SEND_EMAIL", Subject = "should-not-fire-on-reset" }
            ]
        });

        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "frozen@example.com" });
        server.Workflows.GetExecutions().Count.ShouldBe(1);
        server.Workflows.GetExecutions()[0].Status.ShouldBe("WaitingDelay");
        server.Outbox.GetEmails().ShouldBeEmpty();

        server.Portal.Reset();

        server.Clock.IsFrozen.ShouldBeFalse();
        server.Workflows.GetExecutions().ShouldBeEmpty();
        server.Outbox.GetEmails().ShouldBeEmpty();
    }

    [Fact]
    public async Task Workflow_without_re_enrollment_executes_once_under_concurrent_property_updates()
    {
        await using var server = await HubSpotMockServer.StartNew();
        var contactId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "concurrent@example.com",
            ["lifecyclestage"] = "subscriber"
        }).Value!.Id;

        server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Id = "wf-single-enroll-race",
            Name = "Single enrollment under concurrency",
            ObjectTypeId = "0-1",
            Enabled = true,
            AllowReEnrollment = false,
            Trigger = new WorkflowTrigger
            {
                EventTypes = ["record.propertyChanged"],
                FilterGroups =
                [
                    new QueryFilterGroup([new QueryFilter("lifecyclestage", "EQ", "lead")])
                ]
            },
            Actions =
            [
                new WorkflowAction { Type = "SEND_EMAIL", Subject = "welcome-once" }
            ]
        });

        var barrier = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, 16)
            .Select(i => Task.Run(() =>
            {
                barrier.Wait();
                server.Commands.UpdateRecord("0-1", contactId, new Dictionary<string, string?>
                {
                    ["lifecyclestage"] = "lead",
                    ["jobtitle"] = $"role-{i}"
                });
            }, TestContext.Current.CancellationToken))
            .ToArray();

        barrier.Set();
        await Task.WhenAll(tasks);

        server.Workflows.GetExecutions().Count(e => e.WorkflowId == "wf-single-enroll-race").ShouldBe(1);
        server.Outbox.GetEmails().Count(e => e.Subject == "welcome-once").ShouldBe(1);
    }

    [Fact]
    public async Task DeleteWorkflow_cancels_waiting_delay_executions_and_prevents_overdue_rescheduling()
    {
        await using var server = await HubSpotMockServer.StartNew();
        server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Id = "wf-delete-while-waiting",
            Name = "Delayed workflow to delete",
            ObjectTypeId = "0-1",
            Enabled = true,
            Trigger = new WorkflowTrigger { EventTypes = ["record.created"] },
            Actions =
            [
                new WorkflowAction { Type = "DELAY", DelaySeconds = 1 },
                new WorkflowAction { Type = "SEND_EMAIL", Subject = "deleted-workflow-email" }
            ]
        });

        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "cancel@example.com" });
        var exec = server.Workflows.GetExecutions("wf-delete-while-waiting").Single();
        exec.Status.ShouldBe("WaitingDelay");
        exec.ResumeAt.ShouldNotBeNull();

        server.Workflows.DeleteWorkflow("wf-delete-while-waiting").ShouldBeTrue();

        var afterDelete = server.Workflows.GetExecutions("wf-delete-while-waiting").Single();
        afterDelete.Status.ShouldBe("Cancelled");
        afterDelete.ResumeAt.ShouldBeNull();

        server.Clock.Advance(TimeSpan.FromSeconds(10));
        server.Workflows.ProcessDueDelays().ShouldBe(0);
        server.Outbox.GetEmails().ShouldBeEmpty();
    }

    [Fact]
    public async Task FilterCompiler_rejects_unsupported_operators_with_400_across_search_lists_and_workflows()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "alice@example.com" });

        // Standard CRM v3 search rejects misspelled operator with 400
        var searchResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts/search", new
        {
            filterGroups = new[]
            {
                new
                {
                    filters = new[]
                    {
                        new { propertyName = "email", @operator = "EQUALS_TYPO", value = "alice@example.com" }
                    }
                }
            }
        }, TestContext.Current.CancellationToken);
        searchResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // V2025-09 search rejects misspelled operator with 400
        var v202509SearchResp = await http.PostAsJsonAsync("/crm/objects/2025-09/contacts/search", new
        {
            filterGroups = new[]
            {
                new
                {
                    filters = new[]
                    {
                        new { propertyName = "email", @operator = "NOT_AN_OP", value = "alice@example.com" }
                    }
                }
            }
        }, TestContext.Current.CancellationToken);
        v202509SearchResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Dynamic list creation rejects unsupported operator with 400 and does not persist list
        var listResp = await http.PostAsJsonAsync("/crm/v3/lists", new
        {
            name = "Invalid Op List",
            objectTypeId = "0-1",
            processingType = "DYNAMIC",
            filterBranch = new
            {
                filterGroups = new[]
                {
                    new
                    {
                        filters = new[]
                        {
                            new { propertyName = "email", @operator = "BOGUS_OP", value = "alice@example.com" }
                        }
                    }
                }
            }
        }, TestContext.Current.CancellationToken);
        listResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Workflow creation rejects unsupported operator with 400 and does not persist workflow
        var wfResp = await http.PostAsJsonAsync("/_sim/workflows", new
        {
            name = "Invalid Op Workflow",
            objectTypeId = "0-1",
            enabled = true,
            trigger = new
            {
                eventTypes = new[] { "record.created" },
                filterGroups = new[]
                {
                    new
                    {
                        filters = new[]
                        {
                            new { propertyName = "email", @operator = "BOGUS_OP", value = "alice@example.com" }
                        }
                    }
                }
            }
        }, TestContext.Current.CancellationToken);
        wfResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        server.Workflows.GetAllWorkflows().ShouldNotContain(w => w.Name == "Invalid Op Workflow");
    }

    [Fact]
    public async Task CustomSchemaApi_rejects_reserved_system_properties_without_registering_partial_schema()
    {
        await using var server = await HubSpotMockServer.StartNew(opts => opts.StrictValidation = true);
        using var http = new HttpClient { BaseAddress = server.Uri };

        var reservedResp = await http.PostAsJsonAsync("/crm/v3/schemas", new
        {
            name = "vehicles",
            labels = new Dictionary<string, string> { ["singular"] = "Vehicle", ["plural"] = "Vehicles" },
            primaryDisplayProperty = "vin",
            properties = new[]
            {
                new { name = "vin", label = "VIN", type = "string", fieldType = "text" },
                new { name = "hs_object_id", label = "Hijacked ID", type = "string", fieldType = "text" }
            }
        }, TestContext.Current.CancellationToken);
        reservedResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Failed creation must not leave behind a partially registered schema
        server.Registry.GetObjectType("vehicles").ShouldBeNull();

        // Duplicate initial property names are also rejected cleanly without leaving partial state
        var duplicateResp = await http.PostAsJsonAsync("/crm/v3/schemas", new
        {
            name = "vehicles",
            labels = new Dictionary<string, string> { ["singular"] = "Vehicle", ["plural"] = "Vehicles" },
            primaryDisplayProperty = "vin",
            properties = new[]
            {
                new { name = "vin", label = "VIN", type = "string", fieldType = "text" },
                new { name = "VIN", label = "Duplicate VIN", type = "string", fieldType = "text" }
            }
        }, TestContext.Current.CancellationToken);
        duplicateResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        server.Registry.GetObjectType("vehicles").ShouldBeNull();

        // Valid creation after rejected attempts succeeds and keeps hs_object_id read-only
        var validResp = await http.PostAsJsonAsync("/crm/v3/schemas", new
        {
            name = "vehicles",
            labels = new Dictionary<string, string> { ["singular"] = "Vehicle", ["plural"] = "Vehicles" },
            primaryDisplayProperty = "vin",
            properties = new[]
            {
                new { name = "vin", label = "VIN", type = "string", fieldType = "text" }
            }
        }, TestContext.Current.CancellationToken);
        validResp.StatusCode.ShouldBe(HttpStatusCode.Created);

        var schemaDef = server.Registry.GetObjectType("vehicles");
        schemaDef.ShouldNotBeNull();
        server.Registry.GetProperty(schemaDef.ObjectTypeId, "hs_object_id")!.ReadOnlyValue.ShouldBeTrue();
    }

    [Fact]
    public async Task SimulatorApiClient_SearchListsAsync_returns_created_lists_and_member_counts()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var contactId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "vip@example.com",
            ["lifecyclestage"] = "customer"
        }).Value!.Id;

        var createResp = await http.PostAsJsonAsync("/crm/v3/lists", new
        {
            name = "VIP Customers",
            objectTypeId = "0-1",
            processingType = "MANUAL"
        }, TestContext.Current.CancellationToken);
        createResp.EnsureSuccessStatusCode();
        var created = await createResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var listId = created.GetProperty("listId").GetString()!;

        var api = new DamianH.HubSpot.Simulator.Client.Services.SimulatorApiClient(http);
        (await api.AddListMembersAsync(listId, [contactId])).ShouldBeTrue();

        var all = await api.SearchListsAsync();
        all.Count.ShouldBe(1);
        all[0].ListId.ShouldBe(listId);
        all[0].Name.ShouldBe("VIP Customers");
        all[0].Size.ShouldBe(1);

        var filtered = await api.SearchListsAsync("vip");
        filtered.Count.ShouldBe(1);

        var nonMatching = await api.SearchListsAsync("does-not-exist");
        nonMatching.ShouldBeEmpty();

        (await api.RemoveListMembersAsync(listId, [contactId])).ShouldBeTrue();
        (await api.SearchListsAsync())[0].Size.ShouldBe(0);
    }

    [Fact]
    public async Task StrictValidation_rejects_pipeline_only_patch_when_existing_stage_is_incompatible()
    {
        await using var server = await HubSpotMockServer.StartNew(opts => opts.StrictValidation = true);
        using var http = new HttpClient { BaseAddress = server.Uri };

        var enterprisePipeline = server.Registry.CreatePipeline(
            "0-3",
            "Enterprise Sales",
            displayOrder: 1,
            stages: [("Enterprise Discovery", 0, null)]);
        var enterpriseStageId = enterprisePipeline.Stages[0].Id;

        var createResp = await http.PostAsJsonAsync("/crm/v3/objects/deals", new
        {
            properties = new Dictionary<string, string>
            {
                ["dealname"] = "Pipeline Switch Deal",
                ["pipeline"] = "default",
                ["dealstage"] = "appointmentscheduled"
            }
        }, TestContext.Current.CancellationToken);
        createResp.StatusCode.ShouldBe(HttpStatusCode.Created);
        var dealId = (await createResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("id").GetString()!;

        // Pipeline-only PATCH must fail because existing stage 'appointmentscheduled' does not exist in the enterprise pipeline
        var invalidPatch = await http.PatchAsJsonAsync($"/crm/v3/objects/deals/{dealId}", new
        {
            properties = new Dictionary<string, string>
            {
                ["pipeline"] = enterprisePipeline.Id
            }
        }, TestContext.Current.CancellationToken);
        invalidPatch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Updating pipeline together with a valid stage in the target pipeline must succeed
        var validPatch = await http.PatchAsJsonAsync($"/crm/v3/objects/deals/{dealId}", new
        {
            properties = new Dictionary<string, string>
            {
                ["pipeline"] = enterprisePipeline.Id,
                ["dealstage"] = enterpriseStageId
            }
        }, TestContext.Current.CancellationToken);
        validPatch.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task MergeRecords_publishes_association_deleted_for_displaced_primary_edges_and_updates_parent_rollup()
    {
        await using var server = await HubSpotMockServer.StartNew();

        server.Registry.CreateProperty(
            "0-2",
            "total_merged_deal_value",
            "Total Merged Deal Value",
            "number",
            "calculation_rollup",
            calculated: true,
            rollup: new RollupConfig
            {
                TargetObjectType = "0-3",
                TargetProperty = "amount",
                Aggregation = "SUM"
            });

        var companyA = server.Commands.CreateRecord("0-2", new Dictionary<string, string?> { ["name"] = "Company A" }).Value!.Id;
        var companyB = server.Commands.CreateRecord("0-2", new Dictionary<string, string?> { ["name"] = "Company B" }).Value!.Id;
        var deal1 = server.Commands.CreateRecord("0-3", new Dictionary<string, string?> { ["dealname"] = "Deal 1", ["amount"] = "300" }).Value!.Id;
        var deal2 = server.Commands.CreateRecord("0-3", new Dictionary<string, string?> { ["dealname"] = "Deal 2", ["amount"] = "200" }).Value!.Id;

        // Primary deal -> company associations (type 5)
        server.Commands.CreateAssociation("0-3", deal1, "0-2", companyA, 5);
        server.Commands.CreateAssociation("0-3", deal2, "0-2", companyB, 5);

        server.Records.TryGet("0-2", companyA)!.Properties["total_merged_deal_value"].ShouldBe("300");
        server.Records.TryGet("0-2", companyB)!.Properties["total_merged_deal_value"].ShouldBe("200");

        server.Commands.MergeRecords("0-3", deal1, deal2).IsSuccess.ShouldBeTrue();

        // Merging deal2 into deal1 displaces deal1's primary companyA edge in favor of companyB
        var deletedEvents = server.Events.GetRecentEvents(limit: 50)
            .Where(e => e.EventType == "association.deleted")
            .ToList();
        deletedEvents.ShouldContain(e =>
            e.ObjectTypeId == "0-3" &&
            e.RecordId == deal1 &&
            e.Data != null &&
            e.Data.GetValueOrDefault("toObjectId") == companyA);

        server.Records.TryGet("0-2", companyA)!.Properties["total_merged_deal_value"].ShouldBe("0");
        server.Records.TryGet("0-2", companyB)!.Properties["total_merged_deal_value"].ShouldBe("300");
    }

    [Fact]
    public async Task UpdateCustomAssociationType_updates_label_on_existing_forward_and_reverse_edges()
    {
        await using var server = await HubSpotMockServer.StartNew();

        var contactId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "label@example.com" }).Value!.Id;
        var companyId = server.Commands.CreateRecord("0-2", new Dictionary<string, string?> { ["name"] = "Label Co" }).Value!.Id;

        var customType = server.Associations.CreateCustomAssociationType("0-1", "0-2", "partner", "Partner");
        server.Commands.CreateAssociation("0-1", contactId, "0-2", companyId, customType.TypeId);

        server.Associations.GetAssociations("0-1", contactId, "0-2")[0].Label.ShouldBe("Partner");
        server.Associations.GetAssociations("0-2", companyId, "0-1")[0].Label.ShouldBe("Partner");

        server.Associations.UpdateCustomAssociationType(customType.TypeId, "Strategic Partner");

        server.Associations.GetAssociations("0-1", contactId, "0-2")[0].Label.ShouldBe("Strategic Partner");
        server.Associations.GetAssociations("0-2", companyId, "0-1")[0].Label.ShouldBe("Strategic Partner");
    }

    [Fact]
    public async Task WebhookDelivery_preserves_event_attribution_in_changeSource()
    {
        var receivedPayloads = new System.Collections.Concurrent.ConcurrentQueue<JsonElement>();
        var receiverBuilder = WebApplication.CreateBuilder();
        receiverBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var receiver = receiverBuilder.Build();
        receiver.MapPost("/hooks", async (HttpContext ctx) =>
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                receivedPayloads.Enqueue(el.Clone());
            }
            return Results.Ok();
        });
        await receiver.StartAsync(TestContext.Current.CancellationToken);
        var hookUrl = $"{receiver.Urls.First()}/hooks";

        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        (await http.PutAsJsonAsync("/webhooks/v3/901/settings", new { targetUrl = hookUrl }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("/webhooks/v3/901/subscriptions", new
        {
            eventType = "contact.creation",
            active = true
        }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("/webhooks/v3/901/subscriptions", new
        {
            eventType = "contact.propertyChange",
            propertyName = "jobtitle",
            active = true
        }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        // Trigger creation from CRM_UI and property change from WORKFLOW
        var contact = server.Commands.CreateRecord(
            "0-1",
            new Dictionary<string, string?> { ["email"] = "attrib@example.com" },
            attribution: ChangeAttribution.CrmUi).Value!;

        server.Commands.UpdateRecord(
            "0-1",
            contact.Id,
            new Dictionary<string, string?> { ["jobtitle"] = "Automated Role" },
            attribution: ChangeAttribution.Workflow);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline && receivedPayloads.Count < 2)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        var items = receivedPayloads.ToArray();
        items.ShouldContain(el =>
            el.GetProperty("subscriptionType").GetString() == "contact.creation" &&
            el.GetProperty("changeSource").GetString() == "CRM_UI");
        items.ShouldContain(el =>
            el.GetProperty("subscriptionType").GetString() == "contact.propertyChange" &&
            el.GetProperty("changeSource").GetString() == "WORKFLOWS");
    }

    [Fact]
    public async Task SimulatorApiClient_SearchObjectsAsync_returns_explicit_error_on_simulated_fault_or_rate_limit()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        server.Faults.AddRule(new DamianH.HubSpot.MockServer.Policies.FaultRule
        {
            PathPattern = "/crm/v3/objects/*/search",
            Method = "POST",
            StatusCode = 503,
            ErrorMessage = "Simulated outage",
            Enabled = true
        });

        var api = new DamianH.HubSpot.Simulator.Client.Services.SimulatorApiClient(http);
        var resp = await api.SearchObjectsAsync("0-1", limit: 10);

        resp.IsError.ShouldBeTrue();
        resp.StatusCode.ShouldBe(503);
        resp.Error.ShouldNotBeNull();
        resp.Error.ShouldContain("Simulated outage");
        resp.Results.ShouldBeEmpty();
    }

    [Fact]
    public async Task SchemaAssociation_registers_in_AssociationGraph_with_matching_id_for_inline_create_and_cleans_up_on_delete()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        // Allocate an unrelated custom association type first so ID sequences would collide if unshared
        var unrelatedLabelResp = await http.PostAsJsonAsync("/crm/v4/associations/contacts/companies/labels", new
        {
            name = "unrelated_custom",
            label = "Unrelated Custom"
        }, TestContext.Current.CancellationToken);
        unrelatedLabelResp.EnsureSuccessStatusCode();
        var unrelatedLabelBody = await unrelatedLabelResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var unrelatedTypeId = unrelatedLabelBody.GetProperty("typeId").GetInt32();

        // Create custom schema "cars" with an inline associatedObjects entry for companies
        var schemaResp = await http.PostAsJsonAsync("/crm/v3/schemas", new
        {
            name = "cars",
            labels = new Dictionary<string, string> { ["singular"] = "Car", ["plural"] = "Cars" },
            primaryDisplayProperty = "model",
            associatedObjects = new[] { "companies" },
            properties = new[]
            {
                new { name = "model", label = "Model", type = "string", fieldType = "text" }
            }
        }, TestContext.Current.CancellationToken);
        schemaResp.EnsureSuccessStatusCode();
        var schemaBody = await schemaResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var carTypeId = schemaBody.GetProperty("objectTypeId").GetString()!;

        // Inline associatedObjects must register both forward and reciprocal specs in AssociationGraph
        var initialAssocs = schemaBody.GetProperty("associations").EnumerateArray().ToList();
        initialAssocs.Count.ShouldBe(2);
        var carToCompanyDef = initialAssocs.Single(a => a.GetProperty("fromObjectTypeId").GetString() == carTypeId);
        var companyToCarDef = initialAssocs.Single(a => a.GetProperty("fromObjectTypeId").GetString() == "0-2");
        var carToCompanyId = int.Parse(carToCompanyDef.GetProperty("id").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        var companyToCarId = int.Parse(companyToCarDef.GetProperty("id").GetString()!, System.Globalization.CultureInfo.InvariantCulture);

        var carToCompanySpec = server.Associations.GetAssociationType(carToCompanyId);
        carToCompanySpec.ShouldNotBeNull();
        carToCompanySpec.ToObjectTypeId.ShouldBe("0-2");
        carToCompanySpec.InverseTypeId.ShouldBe(companyToCarId);

        // Create schema association definition cars -> contacts using Kiota-style toObjectTypeId
        var assocDefResp = await http.PostAsJsonAsync($"/crm/v3/schemas/{carTypeId}/associations", new
        {
            toObjectTypeId = "contacts",
            name = "car_to_owner",
            label = "Car Owner"
        }, TestContext.Current.CancellationToken);
        assocDefResp.StatusCode.ShouldBe(HttpStatusCode.Created);
        var assocDefBody = await assocDefResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var assocTypeIdStr = assocDefBody.GetProperty("id").GetString()!;
        var assocTypeId = int.Parse(assocTypeIdStr, System.Globalization.CultureInfo.InvariantCulture);

        // Must be registered in AssociationGraph with the exact same ID, target object type, and reciprocal spec
        var spec = server.Associations.GetAssociationType(assocTypeId);
        spec.ShouldNotBeNull();
        spec.FromObjectTypeId.ShouldBe(carTypeId);
        spec.ToObjectTypeId.ShouldBe("0-1");
        spec.InverseTypeId.ShouldNotBeNull();
        var inverseTypeId = spec.InverseTypeId ?? throw new InvalidOperationException("Expected reciprocal association type ID.");

        var inverseSpec = server.Associations.GetAssociationType(inverseTypeId);
        inverseSpec.ShouldNotBeNull();
        inverseSpec.FromObjectTypeId.ShouldBe("0-1");
        inverseSpec.ToObjectTypeId.ShouldBe(carTypeId);
        inverseSpec.InverseTypeId.ShouldBe(assocTypeId);

        // Create a contact and company, then create a car with inline associations using both schema-returned IDs
        var contactId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "car-owner@example.com"
        }).Value!.Id;
        var companyId = server.Commands.CreateRecord("0-2", new Dictionary<string, string?>
        {
            ["name"] = "Garage Corp"
        }).Value!.Id;

        var createCarResp = await http.PostAsJsonAsync($"/crm/v3/objects/{carTypeId}", new
        {
            properties = new Dictionary<string, string> { ["model"] = "GT" },
            associations = new[]
            {
                new
                {
                    to = new { id = contactId },
                    types = new[]
                    {
                        new { associationCategory = "USER_DEFINED", associationTypeId = assocTypeId }
                    }
                },
                new
                {
                    to = new { id = companyId },
                    types = new[]
                    {
                        new { associationCategory = "USER_DEFINED", associationTypeId = carToCompanyId }
                    }
                }
            }
        }, TestContext.Current.CancellationToken);
        createCarResp.StatusCode.ShouldBe(HttpStatusCode.Created);
        var carBody = await createCarResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var carId = carBody.GetProperty("id").GetString()!;

        // Forward and reciprocal edges must target 0-1 and 0-2 (not fall back to self-type carTypeId)
        var forwardEdges = server.Associations.GetAssociations(carTypeId, carId, "0-1");
        forwardEdges.Count.ShouldBe(1);
        forwardEdges[0].ToObjectId.ShouldBe(contactId);
        forwardEdges[0].TypeId.ShouldBe(assocTypeId);

        server.Associations.GetAssociations(carTypeId, carId, "0-2").Count.ShouldBe(1);
        server.Associations.GetAssociations(carTypeId, carId, carTypeId).ShouldBeEmpty();

        var reverseEdges = server.Associations.GetAssociations("0-1", contactId, carTypeId);
        reverseEdges.Count.ShouldBe(1);
        reverseEdges[0].ToObjectId.ShouldBe(carId);
        reverseEdges[0].TypeId.ShouldBe(inverseTypeId);

        // Creating a company with an inline association using the reciprocal type ID must target the custom car schema
        var createCompanyResp = await http.PostAsJsonAsync("/crm/v3/objects/companies", new
        {
            properties = new Dictionary<string, string> { ["name"] = "Showroom LLC" },
            associations = new[]
            {
                new
                {
                    to = new { id = carId },
                    types = new[]
                    {
                        new { associationCategory = "USER_DEFINED", associationTypeId = companyToCarId }
                    }
                }
            }
        }, TestContext.Current.CancellationToken);
        createCompanyResp.StatusCode.ShouldBe(HttpStatusCode.Created);
        var secondCompanyId = (await createCompanyResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("id").GetString()!;
        server.Associations.GetAssociations("0-2", secondCompanyId, carTypeId).Count.ShouldBe(1);

        // Snapshot export -> reset -> import must preserve schema association definitions in both schema API and AssociationGraph
        var snapshotJson = server.Portal.ExportJson();
        server.Portal.Reset();
        server.Associations.GetAssociationType(assocTypeId).ShouldBeNull();
        server.Portal.ImportJson(snapshotJson);
        server.Associations.GetAssociationType(assocTypeId).ShouldNotBeNull();
        server.Associations.GetAssociationType(inverseTypeId).ShouldNotBeNull();

        // Deleting an unrelated or standard or non-numeric association ID under cars must return 404 without removing it
        (await http.DeleteAsync($"/crm/v3/schemas/{carTypeId}/associations/{unrelatedTypeId}", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        server.Associations.GetAssociationType(unrelatedTypeId).ShouldNotBeNull();
        (await http.DeleteAsync($"/crm/v3/schemas/{carTypeId}/associations/1", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        server.Associations.GetAssociationType(1).ShouldNotBeNull();
        (await http.DeleteAsync($"/crm/v3/schemas/{carTypeId}/associations/not-an-int", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Deleting the schema association must remove both forward and reciprocal specs from AssociationGraph and GET schema
        var deleteResp = await http.DeleteAsync($"/crm/v3/schemas/{carTypeId}/associations/{assocTypeIdStr}", TestContext.Current.CancellationToken);
        deleteResp.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        server.Associations.GetAssociationType(assocTypeId).ShouldBeNull();
        server.Associations.GetAssociationType(inverseTypeId).ShouldBeNull();

        var schemaAfterDelete = await http.GetFromJsonAsync<JsonElement>($"/crm/v3/schemas/{carTypeId}", TestContext.Current.CancellationToken);
        schemaAfterDelete.GetProperty("associations").EnumerateArray()
            .Select(a => a.GetProperty("id").GetString())
            .ShouldNotContain(assocTypeIdStr);
    }

    [Fact]
    public async Task WebhookDeliveryService_discards_in_flight_and_queued_deliveries_across_portal_reset_and_snapshot_import()
    {
        var firstRequestArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPhaseArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecondPhase = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestCount = 0;

        var receiverBuilder = WebApplication.CreateBuilder();
        receiverBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var receiver = receiverBuilder.Build();
        receiver.MapPost("/slow-hook", async () =>
        {
            var seq = Interlocked.Increment(ref requestCount);
            if (seq == 1)
            {
                firstRequestArrived.TrySetResult();
                await releaseFirstRequest.Task.WaitAsync(TimeSpan.FromSeconds(5));
                return Results.Ok(new { seq });
            }

            if (seq == 2)
            {
                secondPhaseArrived.TrySetResult();
                await releaseSecondPhase.Task.WaitAsync(TimeSpan.FromSeconds(5));
                return Results.Ok(new { seq });
            }

            return Results.Ok(new { seq });
        });
        await receiver.StartAsync(TestContext.Current.CancellationToken);
        var hookUrl = $"{receiver.Urls.First()}/slow-hook";

        await using var server = await HubSpotMockServer.StartNew(opts =>
        {
            opts.WebhookMaxRetryAttempts = 3;
            opts.WebhookRetryBaseDelay = TimeSpan.FromMilliseconds(50);
        });
        using var http = new HttpClient { BaseAddress = server.Uri };

        var emptySnapshot = server.Portal.ExportJson();

        // Phase 1: in-flight delivery + queued event across POST /_sim/reset
        (await http.PutAsJsonAsync("/webhooks/v3/991/settings", new { targetUrl = hookUrl }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("/webhooks/v3/991/subscriptions", new { eventType = "contact.creation", active = true }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();

        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "inflight-reset@example.com" });
        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "queued-reset@example.com" });

        await firstRequestArrived.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var resetResp = await http.PostAsync("/_sim/reset", content: null, TestContext.Current.CancellationToken);
        resetResp.EnsureSuccessStatusCode();

        releaseFirstRequest.TrySetResult();
        await Task.Delay(250, TestContext.Current.CancellationToken);

        server.Outbox.GetWebhookDeliveries().ShouldBeEmpty();
        Volatile.Read(ref requestCount).ShouldBe(1);

        // Phase 2: in-flight delivery across snapshot import
        (await http.PutAsJsonAsync("/webhooks/v3/992/settings", new { targetUrl = hookUrl }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("/webhooks/v3/992/subscriptions", new { eventType = "contact.creation", active = true }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();

        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "inflight-import@example.com" });
        await secondPhaseArrived.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        server.Portal.ImportJson(emptySnapshot);
        releaseSecondPhase.TrySetResult();
        await Task.Delay(250, TestContext.Current.CancellationToken);

        server.Outbox.GetWebhookDeliveries().ShouldBeEmpty();

        // Phase 3: verify WebhookDeliveryService continues delivering for the new generation
        (await http.PutAsJsonAsync("/webhooks/v3/993/settings", new { targetUrl = hookUrl }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("/webhooks/v3/993/subscriptions", new { eventType = "contact.creation", active = true }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();

        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "after-reset@example.com" });

        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (server.Outbox.GetWebhookDeliveries().Count == 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        var deliveries = server.Outbox.GetWebhookDeliveries();
        deliveries.Count.ShouldBe(1);
        deliveries[0].Succeeded.ShouldBeTrue();
        deliveries[0].AppId.ShouldBe("993");
    }

    [Fact]
    public async Task SimulatorClock_Freeze_at_new_timestamp_resumes_overdue_workflow_delays()
    {
        await using var server = await HubSpotMockServer.StartNew();

        var t0 = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        server.Clock.Freeze(t0);

        server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Id = "wf-freeze-delay",
            Name = "Delayed workflow resumed by Freeze",
            ObjectTypeId = "0-1",
            Enabled = true,
            Trigger = new WorkflowTrigger { EventTypes = ["record.created"] },
            Actions =
            [
                new WorkflowAction { Type = "DELAY", DelaySeconds = 60 },
                new WorkflowAction { Type = "SET_PROPERTY", PropertyName = "city", Value = "AfterFreeze" }
            ]
        });

        var firstContact = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "freeze-frozen@example.com"
        }).Value!;

        server.Workflows.GetExecutions("wf-freeze-delay").Single().Status.ShouldBe("WaitingDelay");
        server.Records.TryGet("0-1", firstContact.Id)!.Properties.GetValueOrDefault("city").ShouldBeNull();

        // Freezing at a new timestamp past ResumeAt notifies ClockAdvanced and resumes the delay
        var t1 = t0.AddMinutes(5);
        server.Clock.Freeze(t1);

        server.Workflows.GetExecutions("wf-freeze-delay").Single().Status.ShouldBe("Completed");
        server.Records.TryGet("0-1", firstContact.Id)!.Properties.GetValueOrDefault("city").ShouldBe("AfterFreeze");

        // Freezing from an unfrozen clock past a pending delay also resumes immediately
        server.Clock.Unfreeze();
        var secondContact = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "freeze-unfrozen@example.com"
        }).Value!;

        server.Workflows.GetExecutions("wf-freeze-delay")
            .Single(e => e.RecordId == secondContact.Id)
            .Status.ShouldBe("WaitingDelay");

        var t2 = server.Clock.GetUtcNow().AddMinutes(5);
        server.Clock.Freeze(t2);

        server.Workflows.GetExecutions("wf-freeze-delay")
            .Single(e => e.RecordId == secondContact.Id)
            .Status.ShouldBe("Completed");
        server.Records.TryGet("0-1", secondContact.Id)!.Properties.GetValueOrDefault("city").ShouldBe("AfterFreeze");

        // Calling Freeze() without a timestamp or with the same timestamp does not spuriously notify ClockAdvanced
        var notifications = 0;
        server.Clock.ClockAdvanced += _ => notifications++;

        server.Clock.Freeze();
        server.Clock.Freeze(t2);
        notifications.ShouldBe(0);

        server.Clock.Freeze(t2.AddSeconds(1));
        notifications.ShouldBe(1);
    }

    [Fact]
    public async Task FilterCompiler_preserves_string_ordering_and_equality_for_string_properties()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "z10@example.com", ["zip"] = "10" });
        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "z2@example.com", ["zip"] = "2" });
        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "z001@example.com", ["zip"] = "001" });
        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "z1@example.com", ["zip"] = "1" });

        var sortResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts/search", new
        {
            sorts = new[] { new { propertyName = "zip", direction = "ASCENDING" } },
            properties = new[] { "zip" }
        }, TestContext.Current.CancellationToken);
        sortResp.EnsureSuccessStatusCode();
        var sortedZips = (await sortResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("results")
            .EnumerateArray()
            .Select(r => r.GetProperty("properties").GetProperty("zip").GetString()!)
            .ToList();
        sortedZips.ShouldBe(["001", "1", "10", "2"]);

        var betweenResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts/search", new
        {
            filterGroups = new[]
            {
                new
                {
                    filters = new[]
                    {
                        new { propertyName = "zip", @operator = "BETWEEN", value = "1", highValue = "1" }
                    }
                }
            },
            properties = new[] { "zip" }
        }, TestContext.Current.CancellationToken);
        betweenResp.EnsureSuccessStatusCode();
        var betweenZips = (await betweenResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("results")
            .EnumerateArray()
            .Select(r => r.GetProperty("properties").GetProperty("zip").GetString()!)
            .ToList();
        betweenZips.ShouldBe(["1"]);

        // Number-typed properties still use numeric sorting and range comparison
        server.Commands.CreateRecord("0-3", new Dictionary<string, string?> { ["dealname"] = "Ten", ["amount"] = "10" });
        server.Commands.CreateRecord("0-3", new Dictionary<string, string?> { ["dealname"] = "Two", ["amount"] = "2" });
        server.Commands.CreateRecord("0-3", new Dictionary<string, string?> { ["dealname"] = "One", ["amount"] = "001" });

        var dealSortResp = await http.PostAsJsonAsync("/crm/v3/objects/deals/search", new
        {
            sorts = new[] { new { propertyName = "amount", direction = "ASCENDING" } },
            properties = new[] { "amount" }
        }, TestContext.Current.CancellationToken);
        dealSortResp.EnsureSuccessStatusCode();
        var sortedAmounts = (await dealSortResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("results")
            .EnumerateArray()
            .Select(r => r.GetProperty("properties").GetProperty("amount").GetString()!)
            .ToList();
        sortedAmounts.ShouldBe(["001", "2", "10"]);

        var dealBetweenResp = await http.PostAsJsonAsync("/crm/v3/objects/deals/search", new
        {
            filterGroups = new[]
            {
                new
                {
                    filters = new[]
                    {
                        new { propertyName = "amount", @operator = "BETWEEN", value = "1", highValue = "1" }
                    }
                }
            },
            properties = new[] { "amount" }
        }, TestContext.Current.CancellationToken);
        dealBetweenResp.EnsureSuccessStatusCode();
        var dealBetweenAmounts = (await dealBetweenResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("results")
            .EnumerateArray()
            .Select(r => r.GetProperty("properties").GetProperty("amount").GetString()!)
            .ToList();
        dealBetweenAmounts.ShouldBe(["001"]);
    }

    [Fact]
    public async Task Date_validation_and_FilterCompiler_reject_and_guard_out_of_range_unix_timestamps()
    {
        await using var strictServer = await HubSpotMockServer.StartNew(opts => opts.StrictValidation = true);
        using var strictHttp = new HttpClient { BaseAddress = strictServer.Uri };

        var overflowHigh = long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var overflowLow = long.MinValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var maxValidMs = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

        // Strict write validation rejects out-of-range Unix millisecond timestamps with 400 INVALID_DATE
        var highWriteResp = await strictHttp.PostAsJsonAsync("/crm/v3/objects/deals", new
        {
            properties = new { dealname = "Overflow High", closedate = overflowHigh }
        }, TestContext.Current.CancellationToken);
        highWriteResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var highWriteBody = await highWriteResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        highWriteBody.GetProperty("errors")[0].GetProperty("error").GetString().ShouldBe("INVALID_DATE");

        var lowWriteResp = await strictHttp.PostAsJsonAsync("/crm/v3/objects/deals", new
        {
            properties = new { dealname = "Overflow Low", closedate = overflowLow }
        }, TestContext.Current.CancellationToken);
        lowWriteResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Valid boundary timestamp succeeds
        var validWriteResp = await strictHttp.PostAsJsonAsync("/crm/v3/objects/deals", new
        {
            properties = new { dealname = "Valid Boundary", closedate = maxValidMs }
        }, TestContext.Current.CancellationToken);
        validWriteResp.StatusCode.ShouldBe(HttpStatusCode.Created);

        // Search filters with out-of-range Unix timestamps fail cleanly with 400 instead of 500
        var invalidGtSearch = await strictHttp.PostAsJsonAsync("/crm/v3/objects/deals/search", new
        {
            filterGroups = new[]
            {
                new
                {
                    filters = new[]
                    {
                        new { propertyName = "closedate", @operator = "GT", value = overflowHigh }
                    }
                }
            }
        }, TestContext.Current.CancellationToken);
        invalidGtSearch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var invalidBetweenSearch = await strictHttp.PostAsJsonAsync("/crm/v3/objects/deals/search", new
        {
            filterGroups = new[]
            {
                new
                {
                    filters = new[]
                    {
                        new { propertyName = "closedate", @operator = "BETWEEN", value = "1700000000000", highValue = overflowHigh }
                    }
                }
            }
        }, TestContext.Current.CancellationToken);
        invalidBetweenSearch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Non-strict records storing out-of-range timestamps must not crash sorting or filtering with 500
        await using var relaxedServer = await HubSpotMockServer.StartNew(opts => opts.StrictValidation = false);
        using var relaxedHttp = new HttpClient { BaseAddress = relaxedServer.Uri };

        relaxedServer.Commands.CreateRecord("0-3", new Dictionary<string, string?>
        {
            ["dealname"] = "Corrupt Date",
            ["closedate"] = overflowHigh
        });
        relaxedServer.Commands.CreateRecord("0-3", new Dictionary<string, string?>
        {
            ["dealname"] = "Valid Date",
            ["closedate"] = "1700000000000"
        });

        var sortResp = await relaxedHttp.PostAsJsonAsync("/crm/v3/objects/deals/search", new
        {
            sorts = new[] { new { propertyName = "closedate", direction = "ASCENDING" } },
            properties = new[] { "dealname", "closedate" }
        }, TestContext.Current.CancellationToken);
        sortResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var sortBody = await sortResp.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        sortBody.GetProperty("total").GetInt32().ShouldBe(2);

        var filterResp = await relaxedHttp.PostAsJsonAsync("/crm/v3/objects/deals/search", new
        {
            filterGroups = new[]
            {
                new
                {
                    filters = new[]
                    {
                        new { propertyName = "closedate", @operator = "GT", value = "1600000000000" }
                    }
                }
            }
        }, TestContext.Current.CancellationToken);
        filterResp.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UiExtensionRegistry_rejects_escaping_symlinks_in_bundle_and_load_directory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"hs-ext-symlink-{Guid.NewGuid():N}");
        var extensionsDir = Path.Combine(tempRoot, "extensions");
        var outsideDir = Path.Combine(tempRoot, "outside");
        var outsideSecretFile = Path.Combine(outsideDir, "secret.js");
        var outsideExtDir = Path.Combine(outsideDir, "outside-ext");
        var goodExtDir = Path.Combine(extensionsDir, "good-ext");
        var escapeParentExtDir = Path.Combine(extensionsDir, "escape-parent-ext");

        Directory.CreateDirectory(extensionsDir);
        Directory.CreateDirectory(outsideDir);
        Directory.CreateDirectory(outsideExtDir);
        Directory.CreateDirectory(goodExtDir);
        Directory.CreateDirectory(escapeParentExtDir);

        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(outsideSecretFile, "console.log('TOP_SECRET_OUTSIDE');", ct);
        await File.WriteAllTextAsync(
            Path.Combine(outsideExtDir, "card-hsmeta.json"),
            """{"uid":"outside-card","type":"card","config":{"name":"Outside","location":"crm.record.tab","entrypoint":"card.js"}}""",
            ct);
        await File.WriteAllTextAsync(
            Path.Combine(outsideExtDir, "card.js"),
            "console.log('OUTSIDE_EXT_SECRET');",
            ct);

        await File.WriteAllTextAsync(
            Path.Combine(goodExtDir, "card-hsmeta.json"),
            """{"uid":"good-card","type":"card","config":{"name":"Good","location":"crm.record.tab","entrypoint":"card.js"}}""",
            ct);
        await File.WriteAllTextAsync(
            Path.Combine(goodExtDir, "card.js"),
            "console.log('LEGITIMATE_EXTENSION');",
            ct);

        await File.WriteAllTextAsync(
            Path.Combine(escapeParentExtDir, "card-hsmeta.json"),
            """{"uid":"escape-parent-card","type":"card","config":{"name":"EscapeParent","location":"crm.record.tab","entrypoint":"linked-dir/secret.js"}}""",
            ct);

        var linkedSubDir = Path.Combine(extensionsDir, "linked-outside-ext");
        var linkedParentDir = Path.Combine(escapeParentExtDir, "linked-dir");
        var dirLinkCreated = TryCreateDirectoryLink(linkedSubDir, outsideExtDir) &&
                             TryCreateDirectoryLink(linkedParentDir, outsideDir);
        dirLinkCreated.ShouldBeTrue();

        var fileLinkPath = Path.Combine(goodExtDir, "secret-link.js");
        var fileLinkCreated = TryCreateFileSymbolicLink(fileLinkPath, outsideSecretFile);

        try
        {
            await using var server = await HubSpotMockServer.StartNew(opts =>
            {
                opts.ExtensionsDirectory = extensionsDir;
            });
            using var http = new HttpClient { BaseAddress = server.Uri };

            // Legitimate extension inside ExtensionsDirectory still loads and serves
            var goodResp = await http.GetAsync("/_sim/extensions/bundle/local-extensions/good-card", ct);
            goodResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await goodResp.Content.ReadAsStringAsync(ct)).ShouldContain("LEGITIMATE_EXTENSION");

            // Escaping directory link during startup directory scan must not load outside-card
            server.Extensions.GetExtensionSource("local-extensions", "outside-card").ShouldBeNull();
            var outsideBundleResp = await http.GetAsync("/_sim/extensions/bundle/local-extensions/outside-card", ct);
            outsideBundleResp.StatusCode.ShouldBe(HttpStatusCode.NotFound);

            // Manifest inside ExtensionsDirectory whose entrypoint traverses a linked parent dir outside root must be rejected
            server.Extensions.GetExtensionSource("local-extensions", "escape-parent-card").ShouldBeNull();
            var escapeParentResp = await http.GetAsync("/_sim/extensions/bundle/local-extensions/escape-parent-card", ct);
            escapeParentResp.StatusCode.ShouldBe(HttpStatusCode.NotFound);

            // Direct programmatic registration pointing through a linked parent directory must also be blocked
            server.Extensions.RegisterExtension(new UiExtensionDefinition
            {
                AppId = "evil-app",
                Uid = "linked-parent-reader",
                Name = "Linked Parent Reader",
                Location = "crm.record.tab",
                EntrypointFilePath = Path.Combine(linkedParentDir, "secret.js")
            });
            server.Extensions.GetExtensionSource("evil-app", "linked-parent-reader").ShouldBeNull();
            (await http.GetAsync("/_sim/extensions/bundle/evil-app/linked-parent-reader", ct))
                .StatusCode.ShouldBe(HttpStatusCode.NotFound);

            if (fileLinkCreated)
            {
                server.Extensions.RegisterExtension(new UiExtensionDefinition
                {
                    AppId = "evil-app",
                    Uid = "file-symlink-reader",
                    Name = "File Symlink Reader",
                    Location = "crm.record.tab",
                    EntrypointFilePath = fileLinkPath
                });
                server.Extensions.GetExtensionSource("evil-app", "file-symlink-reader").ShouldBeNull();
                (await http.GetAsync("/_sim/extensions/bundle/evil-app/file-symlink-reader", ct))
                    .StatusCode.ShouldBe(HttpStatusCode.NotFound);
            }

            // POST /_sim/extensions/load-directory must reject a directory link resolving outside ExtensionsDirectory
            var escapeLoadDirResp = await http.PostAsJsonAsync(
                "/_sim/extensions/load-directory",
                new { path = linkedSubDir },
                ct);
            escapeLoadDirResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

            // POST /_sim/extensions/load-directory still accepts a legitimate subdirectory inside ExtensionsDirectory
            var validLoadDirResp = await http.PostAsJsonAsync(
                "/_sim/extensions/load-directory",
                new { path = goodExtDir },
                ct);
            validLoadDirResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally
        {
            if (Directory.Exists(linkedSubDir))
            {
                Directory.Delete(linkedSubDir, recursive: false);
            }

            if (Directory.Exists(linkedParentDir))
            {
                Directory.Delete(linkedParentDir, recursive: false);
            }

            if (File.Exists(fileLinkPath))
            {
                File.Delete(fileLinkPath);
            }

            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task TimelineEvent_explicit_historical_timestamp_is_preserved_in_outbox_OccurredAt()
    {
        await using var server = await HubSpotMockServer.StartNew();
        var frozenNow = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var historicalTimestamp = new DateTimeOffset(2024, 1, 10, 8, 30, 0, TimeSpan.Zero);
        server.Clock.Freeze(frozenNow);

        using var http = new HttpClient { BaseAddress = server.Uri };
        var ct = TestContext.Current.CancellationToken;

        var historicalResp = await http.PostAsJsonAsync("/crm/v3/timeline/events", new
        {
            eventTemplateId = "tpl-historical",
            objectType = "contacts",
            objectId = "101",
            tokens = new Dictionary<string, string> { ["summary"] = "Backfilled event" },
            timestamp = historicalTimestamp
        }, ct);
        historicalResp.StatusCode.ShouldBe(HttpStatusCode.Created);

        var currentResp = await http.PostAsJsonAsync("/crm/v3/timeline/events", new
        {
            eventTemplateId = "tpl-current",
            objectType = "contacts",
            objectId = "101",
            tokens = new Dictionary<string, string> { ["summary"] = "Live event" }
        }, ct);
        currentResp.StatusCode.ShouldBe(HttpStatusCode.Created);

        var outboxEntries = server.Outbox.GetTimelineEvents();
        var historicalEntry = outboxEntries.Single(e => e.EventTemplateId == "tpl-historical");
        historicalEntry.OccurredAt.ShouldBe(historicalTimestamp);

        var currentEntry = outboxEntries.Single(e => e.EventTemplateId == "tpl-current");
        currentEntry.OccurredAt.ShouldBe(frozenNow);

        var outboxHttpResp = await http.GetFromJsonAsync<JsonElement>("/_sim/outbox/timeline", ct);
        var results = outboxHttpResp.GetProperty("results").EnumerateArray().ToList();
        var historicalJson = results.Single(e => e.GetProperty("eventTemplateId").GetString() == "tpl-historical");
        historicalJson.GetProperty("occurredAt").GetDateTimeOffset().ShouldBe(historicalTimestamp);
    }

    [Fact]
    public async Task Associations_reject_mismatched_type_and_category_on_single_and_batch_routes()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };
        var ct = TestContext.Current.CancellationToken;

        var companyId = server.Commands.CreateRecord("0-2", new Dictionary<string, string?> { ["name"] = "Acme" }).Value!.Id;
        var dealId1 = server.Commands.CreateRecord("0-3", new Dictionary<string, string?> { ["dealname"] = "Deal 1" }).Value!.Id;
        var dealId2 = server.Commands.CreateRecord("0-3", new Dictionary<string, string?> { ["dealname"] = "Deal 2" }).Value!.Id;
        var contactId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "a@example.com" }).Value!.Id;

        // V4 single PUT: companies -> deals with typeId 1 (contact_to_company) must fail with 400 and leave graph untouched
        var v4SingleMismatch = await http.PutAsJsonAsync(
            $"/crm/v4/objects/companies/{companyId}/associations/deals/{dealId1}",
            new[] { new { associationCategory = "HUBSPOT_DEFINED", associationTypeId = 1 } },
            ct);
        v4SingleMismatch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        server.Associations.GetAssociations("companies", companyId).ShouldBeEmpty();
        server.Associations.GetAssociations("deals", dealId1).ShouldBeEmpty();

        // V4 batch create: one valid item + one mismatched item must fail atomically with 400 and mutate nothing
        var v4BatchMismatch = await http.PostAsJsonAsync(
            "/crm/v4/associations/companies/deals/batch/create",
            new
            {
                inputs = new object[]
                {
                    new
                    {
                        from = new { id = companyId },
                        to = new { id = dealId1 },
                        types = new[] { new { associationCategory = "HUBSPOT_DEFINED", associationTypeId = 342 } }
                    },
                    new
                    {
                        from = new { id = companyId },
                        to = new { id = dealId2 },
                        types = new[] { new { associationCategory = "HUBSPOT_DEFINED", associationTypeId = 1 } }
                    }
                }
            },
            ct);
        v4BatchMismatch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        server.Associations.GetAssociations("companies", companyId).ShouldBeEmpty();
        server.Associations.GetAssociations("deals", dealId1).ShouldBeEmpty();
        server.Associations.GetAssociations("deals", dealId2).ShouldBeEmpty();

        // V4 single PUT: matching object pair (contacts -> companies, typeId 1) with mismatched category must fail with 400
        var v4CategoryMismatch = await http.PutAsJsonAsync(
            $"/crm/v4/objects/contacts/{contactId}/associations/companies/{companyId}",
            new[] { new { associationCategory = "USER_DEFINED", associationTypeId = 1 } },
            ct);
        v4CategoryMismatch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        server.Associations.GetAssociations("contacts", contactId).ShouldBeEmpty();

        // V3 single PUT (numeric and named) and V3 batch create must also reject mismatched types
        var v3ObjectPutNumeric = await http.PutAsync(
            $"/crm/v3/objects/companies/{companyId}/associations/deals/{dealId1}/1",
            null,
            ct);
        v3ObjectPutNumeric.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var v3ObjectPutNamed = await http.PutAsync(
            $"/crm/v3/objects/companies/{companyId}/associations/deals/{dealId1}/contact_to_company",
            null,
            ct);
        v3ObjectPutNamed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var v3BatchMismatch = await http.PostAsJsonAsync(
            "/crm/v3/associations/companies/deals/batch/create",
            new
            {
                inputs = new[]
                {
                    new { from = new { id = companyId }, to = new { id = dealId1 }, type = "1" }
                }
            },
            ct);
        v3BatchMismatch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // V202509 batch create must also reject mismatched types
        var v202509BatchMismatch = await http.PostAsJsonAsync(
            "/crm/v202509/associations/companies/deals/batch/create",
            new
            {
                inputs = new[]
                {
                    new
                    {
                        from = new { id = companyId },
                        to = new { id = dealId1 },
                        types = new[] { new { associationCategory = "HUBSPOT_DEFINED", associationTypeId = 1 } }
                    }
                }
            },
            ct);
        v202509BatchMismatch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        server.Associations.GetAssociations("companies", companyId).ShouldBeEmpty();

        // Matching type (company_to_deal_unlabeled = 342) still succeeds and creates the proper reciprocal (deal_to_company_unlabeled = 341)
        var validPut = await http.PutAsJsonAsync(
            $"/crm/v4/objects/companies/{companyId}/associations/deals/{dealId1}",
            new[] { new { associationCategory = "HUBSPOT_DEFINED", associationTypeId = 342 } },
            ct);
        validPut.StatusCode.ShouldBe(HttpStatusCode.OK);
        var forwardEdges = server.Associations.GetAssociations("companies", companyId, "deals");
        forwardEdges.Count.ShouldBe(1);
        forwardEdges[0].TypeId.ShouldBe(342);
        var reciprocalEdges = server.Associations.GetAssociations("deals", dealId1, "companies");
        reciprocalEdges.Count.ShouldBe(1);
        reciprocalEdges[0].TypeId.ShouldBe(341);
    }

    [Fact]
    public async Task DynamicList_explicit_null_filterBranch_does_not_match_all_on_create_or_overwrite_on_patch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var vipId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "vip@example.com",
            ["jobtitle"] = "VIP"
        }).Value!.Id;
        var otherId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "other@example.com",
            ["jobtitle"] = "Regular"
        }).Value!.Id;

        // 1. POST with explicit "filterBranch": null must keep empty membership (not match-all)
        var createNullResp = await http.PostAsJsonAsync("/crm/v3/lists", new
        {
            name = "Null Filter List",
            objectTypeId = "0-1",
            processingType = "DYNAMIC",
            filterBranch = (object?)null
        }, ct);
        createNullResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var createdNull = await createNullResp.Content.ReadFromJsonAsync<JsonElement>(ct);
        var nullListId = createdNull.GetProperty("listId").GetString()!;

        var nullMembersResp = await http.GetFromJsonAsync<JsonElement>($"/crm/v3/lists/{nullListId}/memberships", ct);
        nullMembersResp.GetProperty("results").GetArrayLength().ShouldBe(0);

        // 2. PATCH with explicit "filterBranch": null must preserve the existing filter and membership
        var createFilteredResp = await http.PostAsJsonAsync("/crm/v3/lists", new
        {
            name = "VIP Contacts",
            objectTypeId = "0-1",
            processingType = "DYNAMIC",
            filterBranch = new
            {
                filterGroups = new[]
                {
                    new
                    {
                        filters = new[]
                        {
                            new { propertyName = "jobtitle", @operator = "EQ", value = "VIP" }
                        }
                    }
                }
            }
        }, ct);
        createFilteredResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var filteredListId = (await createFilteredResp.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("listId").GetString()!;

        var patchNullResp = await http.PatchAsJsonAsync($"/crm/v3/lists/{filteredListId}", new
        {
            name = "VIP Contacts Renamed",
            filterBranch = (object?)null
        }, ct);
        patchNullResp.StatusCode.ShouldBe(HttpStatusCode.OK);

        var membersAfterPatch = await http.GetFromJsonAsync<JsonElement>($"/crm/v3/lists/{filteredListId}/memberships", ct);
        var memberIds = membersAfterPatch.GetProperty("results").EnumerateArray()
            .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetProperty("recordId").GetString()!)
            .ToList();
        memberIds.ShouldBe([vipId]);
        memberIds.ShouldNotContain(otherId);
    }

    [Fact]
    public async Task Timeline_event_with_objectType_alias_triggers_canonical_contact_workflow()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Name = "On Contact Timeline Event",
            ObjectTypeId = "0-1",
            Enabled = true,
            Trigger = new WorkflowTrigger { EventTypes = ["timeline.recorded"] },
            Actions =
            [
                new WorkflowAction { Type = "SET_PROPERTY", PropertyName = "jobtitle", Value = "TimelineTriggered" }
            ]
        });

        var contactId = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "timeline-wf@example.com"
        }).Value!.Id;

        var resp = await http.PostAsJsonAsync("/crm/v3/timeline/events", new
        {
            eventTemplateId = "tpl-alias-test",
            objectType = "contacts",
            objectId = contactId,
            tokens = new Dictionary<string, object> { ["detail"] = "clicked" }
        }, ct);
        resp.StatusCode.ShouldBe(HttpStatusCode.Created);

        var updated = server.Records.TryGet("0-1", contactId)!;
        updated.Properties.GetValueOrDefault("jobtitle").ShouldBe("TimelineTriggered");
    }

    [Fact]
    public async Task Frozen_historical_clock_uses_wall_clock_for_v3_signature_timestamps_while_preserving_virtual_log_timestamps()
    {
        var ct = TestContext.Current.CancellationToken;
        var historicalTime = new DateTimeOffset(2020, 1, 15, 12, 0, 0, TimeSpan.Zero);

        string? webhookTs = null;
        string? webhookSig = null;
        string? webhookBody = null;
        var webhookReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        string? proxyTs = null;
        string? proxySig = null;
        string? proxyUri = null;

        var receiverBuilder = WebApplication.CreateBuilder();
        receiverBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var receiver = receiverBuilder.Build();
        receiver.MapPost("/hook", async (HttpContext ctx) =>
        {
            webhookTs = ctx.Request.Headers["X-HubSpot-Request-Timestamp"].ToString();
            webhookSig = ctx.Request.Headers["X-HubSpot-Signature-v3"].ToString();
            using var reader = new StreamReader(ctx.Request.Body);
            webhookBody = await reader.ReadToEndAsync(ct);
            webhookReceived.TrySetResult();
            return Results.Ok();
        });
        receiver.MapGet("/ext", (HttpContext ctx) =>
        {
            proxyTs = ctx.Request.Headers["X-HubSpot-Request-Timestamp"].ToString();
            proxySig = ctx.Request.Headers["X-HubSpot-Signature-v3"].ToString();
            proxyUri = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.Path}{ctx.Request.QueryString}";
            return Results.Ok(new { ok = true });
        });
        await receiver.StartAsync(ct);
        var receiverBase = receiver.Urls.First();

        const string secret = "frozen-clock-secret";
        await using var server = await HubSpotMockServer.StartNew(opts =>
        {
            opts.WebhookClientSecret = secret;
        });
        server.Clock.Freeze(historicalTime);

        using var http = new HttpClient { BaseAddress = server.Uri };

        // 1. Outbound webhook delivery under frozen historical clock
        var hookUrl = $"{receiverBase}/hook";
        var settingsResp = await http.PutAsJsonAsync("/webhooks/v3/9001/settings", new
        {
            targetUrl = hookUrl,
            throttling = new { maxConcurrentRequests = 10 }
        }, ct);
        settingsResp.EnsureSuccessStatusCode();

        var subResp = await http.PostAsJsonAsync("/webhooks/v3/9001/subscriptions", new
        {
            eventType = "contact.creation",
            active = true
        }, ct);
        subResp.EnsureSuccessStatusCode();

        var beforeWall = DateTimeOffset.UtcNow.AddSeconds(-30);
        server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "frozen@example.com" });

        await webhookReceived.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        var afterWall = DateTimeOffset.UtcNow.AddSeconds(30);

        webhookTs.ShouldNotBeNullOrWhiteSpace();
        var webhookTsMs = long.Parse(webhookTs!, System.Globalization.CultureInfo.InvariantCulture);
        var webhookSignedAt = DateTimeOffset.FromUnixTimeMilliseconds(webhookTsMs);
        webhookSignedAt.ShouldBeGreaterThanOrEqualTo(beforeWall);
        webhookSignedAt.ShouldBeLessThanOrEqualTo(afterWall);
        WebhookSignatureV3.Verify(secret, "POST", hookUrl, webhookBody!, webhookTs!, webhookSig!).ShouldBeTrue();

        var deliveryLog = server.Outbox.GetWebhookDeliveries(10).FirstOrDefault();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (deliveryLog is null && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(25, ct);
            deliveryLog = server.Outbox.GetWebhookDeliveries(10).FirstOrDefault();
        }

        deliveryLog.ShouldNotBeNull();
        deliveryLog.Timestamp.ShouldBe(historicalTime);

        // 2. Proxied extension fetch under frozen historical clock
        server.Extensions.RegisterApp(new UiExtensionApp
        {
            AppId = "frozen-ext-app",
            Uid = "frozen-ext-app",
            Name = "Frozen Ext App",
            ClientSecret = secret,
            PermittedFetchUrls = [receiverBase],
            AllowLocalhostFetch = false
        });

        var proxyResp = await http.PostAsJsonAsync("/_sim/extensions/proxy", new
        {
            appId = "frozen-ext-app",
            url = $"{receiverBase}/ext",
            method = "GET"
        }, ct);
        proxyResp.EnsureSuccessStatusCode();

        proxyTs.ShouldNotBeNullOrWhiteSpace();
        var proxySignedAt = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(proxyTs!, System.Globalization.CultureInfo.InvariantCulture));
        proxySignedAt.ShouldBeGreaterThanOrEqualTo(beforeWall);
        proxySignedAt.ShouldBeLessThanOrEqualTo(DateTimeOffset.UtcNow.AddSeconds(30));
        WebhookSignatureV3.Verify(secret, "GET", proxyUri!, string.Empty, proxyTs!, proxySig!).ShouldBeTrue();

        var extLog = server.Extensions.GetLogs(10).First(l => l.AppId == "frozen-ext-app");
        extLog.Timestamp.ShouldBe(historicalTime);
    }

    [Fact]
    public async Task UiExtensionRegistry_orphan_card_manifest_with_sibling_app_uses_local_extensions_fallback()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"hs-sim-ext-orphan-{Guid.NewGuid():N}");
        var appDir = Path.Combine(tempRoot, "sibling-app");
        var appCardsDir = Path.Combine(appDir, "cards");
        var orphanDir = Path.Combine(tempRoot, "orphan-cards");
        Directory.CreateDirectory(appCardsDir);
        Directory.CreateDirectory(orphanDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(appDir, "app-hsmeta.json"), """
                {
                  "uid": "sibling-app",
                  "type": "app",
                  "config": {
                    "name": "Sibling App",
                    "permittedUrls": {
                      "fetch": ["https://secret.sibling.example"]
                    }
                  }
                }
                """, TestContext.Current.CancellationToken);

            await File.WriteAllTextAsync(Path.Combine(appCardsDir, "owned-card-hsmeta.json"), """
                {
                  "uid": "owned-card",
                  "type": "card",
                  "config": {
                    "name": "Owned Card",
                    "location": "crm.record.tab",
                    "objectTypes": ["contacts"]
                  }
                }
                """, TestContext.Current.CancellationToken);

            await File.WriteAllTextAsync(Path.Combine(orphanDir, "orphan-card-hsmeta.json"), """
                {
                  "uid": "orphan-card",
                  "type": "card",
                  "config": {
                    "name": "Orphan Card",
                    "location": "crm.record.tab",
                    "objectTypes": ["contacts"]
                  }
                }
                """, TestContext.Current.CancellationToken);

            var clock = new SimulatorClock();
            var options = new HubSpotSimulatorOptions();
            var registry = new UiExtensionRegistry(new ObjectTypeRegistry(clock, options), options, clock);
            registry.LoadFromDirectory(tempRoot);

            var ownedCard = registry.GetExtension("sibling-app", "owned-card");
            ownedCard.ShouldNotBeNull();
            ownedCard.AppId.ShouldBe("sibling-app");

            registry.GetExtension("sibling-app", "orphan-card").ShouldBeNull();

            var orphanCard = registry.GetExtension("local-extensions", "orphan-card");
            orphanCard.ShouldNotBeNull();
            orphanCard.AppId.ShouldBe("local-extensions");

            var localApp = registry.GetApp("local-extensions");
            localApp.ShouldNotBeNull();
            localApp.PermittedFetchUrls.ShouldNotContain("https://secret.sibling.example");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void CrmRecordStore_TryUpdate_and_Update_reject_archived_records()
    {
        var clock = new SimulatorClock();
        var store = new CrmRecordStore(clock);

        var created = store.Create("0-1", new Dictionary<string, string?>
        {
            ["email"] = "archived-check@example.com",
            ["firstname"] = "Before"
        });

        store.Archive("0-1", created.Id).ShouldBeTrue();
        var archivedSnapshot = store.TryGet("0-1", created.Id, includeArchived: true);
        archivedSnapshot.ShouldNotBeNull();
        archivedSnapshot.Archived.ShouldBeTrue();

        var updated = store.TryUpdate(
            "0-1",
            created.Id,
            new Dictionary<string, string?> { ["firstname"] = "After" },
            ["email"],
            out var updateResult,
            out var conflict);

        updated.ShouldBeFalse();
        updateResult.ShouldBeNull();
        conflict.ShouldBeNull();

        store.Update("0-1", created.Id, new Dictionary<string, string?> { ["firstname"] = "AfterDirect" })
            .ShouldBeNull();

        var after = store.TryGet("0-1", created.Id, includeArchived: true);
        after.ShouldNotBeNull();
        after.Properties["firstname"].ShouldBe("Before");
        after.UpdatedAt.ShouldBe(archivedSnapshot.UpdatedAt);
    }

    [Fact]
    public async Task ExtensionRoutes_do_not_expose_clientSecret_in_app_responses_while_preserving_snapshots()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = Path.Combine(Path.GetTempPath(), $"hs-sim-ext-secret-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        const string secret = "super-sensitive-signing-secret-xyz";

        try
        {
            await using var server = await HubSpotMockServer.StartNew(opts => opts.ExtensionsDirectory = tempRoot);
            using var http = new HttpClient { BaseAddress = server.Uri };

            // POST /_sim/extensions response must omit clientSecret
            var postResp = await http.PostAsJsonAsync("/_sim/extensions", new
            {
                app = new
                {
                    appId = "secret-app",
                    uid = "secret-app",
                    name = "Secret App",
                    clientSecret = secret
                }
            }, ct);
            postResp.StatusCode.ShouldBe(HttpStatusCode.Created);
            var postBody = await postResp.Content.ReadAsStringAsync(ct);
            postBody.ShouldNotContain(secret);
            postBody.ShouldNotContain("clientSecret", Case.Insensitive);
            postBody.ShouldContain("secret-app");

            // GET /_sim/extensions response must omit clientSecret (including built-in demo app)
            var getBody = await http.GetStringAsync("/_sim/extensions", ct);
            getBody.ShouldNotContain(secret);
            getBody.ShouldNotContain("sim-demo-app-secret");
            getBody.ShouldNotContain("clientSecret", Case.Insensitive);
            getBody.ShouldContain("secret-app");

            // POST /_sim/extensions/load-directory response must omit clientSecret
            var loadResp = await http.PostAsJsonAsync("/_sim/extensions/load-directory", new { path = tempRoot }, ct);
            loadResp.EnsureSuccessStatusCode();
            var loadBody = await loadResp.Content.ReadAsStringAsync(ct);
            loadBody.ShouldNotContain(secret);
            loadBody.ShouldNotContain("sim-demo-app-secret");
            loadBody.ShouldNotContain("clientSecret", Case.Insensitive);

            // Server-side registry and snapshot round-trip must still preserve ClientSecret
            server.Extensions.GetApp("secret-app")!.ClientSecret.ShouldBe(secret);
            var snapshot = server.Extensions.ExportSnapshot();
            server.Extensions.ImportSnapshot(snapshot);
            server.Extensions.GetApp("secret-app")!.ClientSecret.ShouldBe(secret);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task CommandBus_UpdateRecord_concurrent_pipeline_and_stage_patches_never_produce_invalid_combination()
    {
        await using var server = await HubSpotMockServer.StartNew();
        var pipelineB = server.Registry.CreatePipeline("0-3", "Pipeline B", 1, [("Stage B1", 0, null)]);
        var pipelineBId = pipelineB.Id;
        var stageB1Id = pipelineB.Stages[0].Id;

        for (var iteration = 0; iteration < 25; iteration++)
        {
            var created = server.Commands.CreateRecord("0-3", new Dictionary<string, string?>
            {
                ["dealname"] = $"Race Deal {iteration}",
                ["pipeline"] = "default",
                ["dealstage"] = "appointmentscheduled"
            });
            created.IsSuccess.ShouldBeTrue();
            var dealId = created.Value!.Id;

            using var barrier = new Barrier(2);
            var movePipeline = Task.Run(() =>
            {
                barrier.SignalAndWait();
                return server.Commands.UpdateRecord("0-3", dealId, new Dictionary<string, string?>
                {
                    ["pipeline"] = pipelineBId,
                    ["dealstage"] = stageB1Id
                });
            }, TestContext.Current.CancellationToken);

            var advanceStageInDefault = Task.Run(() =>
            {
                barrier.SignalAndWait();
                return server.Commands.UpdateRecord("0-3", dealId, new Dictionary<string, string?>
                {
                    ["dealstage"] = "qualifiedtobuy"
                });
            }, TestContext.Current.CancellationToken);

            await Task.WhenAll(movePipeline, advanceStageInDefault);

            var finalDeal = server.Records.TryGet("0-3", dealId);
            finalDeal.ShouldNotBeNull();
            var finalPipeline = finalDeal.Properties["pipeline"];
            var finalStage = finalDeal.Properties["dealstage"];

            // Final state must never mix pipelineB with default pipeline's qualifiedtobuy stage
            if (finalPipeline == pipelineBId)
            {
                finalStage.ShouldBe(stageB1Id);
            }
            else
            {
                finalPipeline.ShouldBe("default");
                finalStage.ShouldBe("qualifiedtobuy");
            }
        }
    }

    [Fact]
    public async Task CalculatedPropertyEngine_concurrent_updates_never_leave_stale_calculated_value()
    {
        await using var server = await HubSpotMockServer.StartNew();

        server.Registry.CreateProperty("0-1", "quantity", "Quantity", "number", "number");
        server.Registry.CreateProperty(
            "0-1",
            "double_quantity",
            "Double Quantity",
            "number",
            "calculation_equation",
            calculated: true,
            calculationFormula: "quantity * 2");

        var created = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "calc-race@example.com",
            ["quantity"] = "1"
        });
        created.IsSuccess.ShouldBeTrue();
        var contactId = created.Value!.Id;

        for (var iteration = 0; iteration < 30; iteration++)
        {
            var valA = (iteration * 2 + 10).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var valB = (iteration * 2 + 11).ToString(System.Globalization.CultureInfo.InvariantCulture);

            using var barrier = new Barrier(2);
            var t1 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                return server.Commands.UpdateRecord("0-1", contactId, new Dictionary<string, string?> { ["quantity"] = valA });
            }, TestContext.Current.CancellationToken);

            var t2 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                return server.Commands.UpdateRecord("0-1", contactId, new Dictionary<string, string?> { ["quantity"] = valB });
            }, TestContext.Current.CancellationToken);

            await Task.WhenAll(t1, t2);

            var finalContact = server.Records.TryGet("0-1", contactId);
            finalContact.ShouldNotBeNull();
            var finalQty = int.Parse(finalContact.Properties["quantity"]!, System.Globalization.CultureInfo.InvariantCulture);
            var finalDouble = int.Parse(finalContact.Properties["double_quantity"]!, System.Globalization.CultureInfo.InvariantCulture);
            finalDouble.ShouldBe(finalQty * 2);
        }
    }

    [Fact]
    public async Task DynamicListEngine_concurrent_record_updates_and_list_evaluations_keep_membership_consistent()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var createListResponse = await http.PostAsJsonAsync(
            "/crm/v3/lists",
            new
            {
                name = "Concurrent Customers",
                objectTypeId = "0-1",
                processingType = "DYNAMIC",
                filterBranch = new
                {
                    filterGroups = new[]
                    {
                        new
                        {
                            filters = new[]
                            {
                                new { propertyName = "lifecyclestage", @operator = "EQ", value = "customer" }
                            }
                        }
                    }
                }
            },
            TestContext.Current.CancellationToken);
        createListResponse.IsSuccessStatusCode.ShouldBeTrue();

        using var listDoc = JsonDocument.Parse(await createListResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var listId = listDoc.RootElement.GetProperty("listId").GetString()!;

        var created = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "list-race@example.com",
            ["lifecyclestage"] = "lead"
        });
        created.IsSuccess.ShouldBeTrue();
        var contactId = created.Value!.Id;

        for (var iteration = 0; iteration < 30; iteration++)
        {
            using var barrier = new Barrier(3);
            var t1 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                server.Commands.UpdateRecord("0-1", contactId, new Dictionary<string, string?> { ["lifecyclestage"] = "customer" });
            }, TestContext.Current.CancellationToken);

            var t2 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                server.Commands.UpdateRecord("0-1", contactId, new Dictionary<string, string?> { ["lifecyclestage"] = "lead" });
            }, TestContext.Current.CancellationToken);

            var t3 = Task.Run(async () =>
            {
                barrier.SignalAndWait();
                using var patchResp = await http.PatchAsJsonAsync(
                    $"/crm/v3/lists/{listId}",
                    new
                    {
                        filterBranch = new
                        {
                            filterGroups = new[]
                            {
                                new
                                {
                                    filters = new[]
                                    {
                                        new { propertyName = "lifecyclestage", @operator = "EQ", value = "customer" }
                                    }
                                }
                            }
                        }
                    },
                    TestContext.Current.CancellationToken);
                patchResp.IsSuccessStatusCode.ShouldBeTrue();
            }, TestContext.Current.CancellationToken);

            await Task.WhenAll(t1, t2, t3);

            var finalContact = server.Records.TryGet("0-1", contactId);
            finalContact.ShouldNotBeNull();
            var expectedMember = string.Equals(finalContact.Properties["lifecyclestage"], "customer", StringComparison.Ordinal);

            var membersJson = await http.GetStringAsync($"/crm/v3/lists/{listId}/memberships", TestContext.Current.CancellationToken);
            using var membersDoc = JsonDocument.Parse(membersJson);
            var memberIds = membersDoc.RootElement.GetProperty("results")
                .EnumerateArray()
                .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetProperty("recordId").GetString())
                .ToHashSet(StringComparer.Ordinal);

            memberIds.Contains(contactId).ShouldBe(expectedMember);
        }
    }

    [Fact]
    public async Task AssociationGraph_FormatAssociationsForQuery_is_safe_under_concurrent_custom_type_mutations()
    {
        await using var server = await HubSpotMockServer.StartNew();

        var contact = server.Commands.CreateRecord("0-1", new Dictionary<string, string?> { ["email"] = "assoc-race@example.com" }).Value!;
        var company = server.Commands.CreateRecord("0-2", new Dictionary<string, string?> { ["name"] = "Assoc Co" }).Value!;
        var customSpec = server.Associations.CreateCustomAssociationType("0-1", "0-2", "initial_label", "Initial Label");
        server.Associations.Create("0-1", contact.Id, "0-2", company.Id, customSpec.TypeId, out _, customSpec.Category, customSpec.Label);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var writer = Task.Run(() =>
        {
            for (var i = 0; i < 100 && !cts.IsCancellationRequested; i++)
            {
                var temp = server.Associations.CreateCustomAssociationType("0-1", "0-2", $"temp_{i}", $"Temp {i}");
                server.Associations.UpdateCustomAssociationType(temp.TypeId, $"Updated {i}");
                server.Associations.DeleteCustomAssociationType(temp.TypeId);
            }
        }, cts.Token);

        var reader = Task.Run(() =>
        {
            for (var i = 0; i < 200 && !cts.IsCancellationRequested; i++)
            {
                var formatted = server.Associations.FormatAssociationsForQuery("0-1", contact.Id, ["companies"]);
                formatted.ShouldNotBeNull();
                formatted.ContainsKey("companies").ShouldBeTrue();
            }
        }, cts.Token);

        await Task.WhenAll(writer, reader);
    }

    [Fact]
    public async Task WorkflowEngine_concurrent_increment_property_never_loses_updates()
    {
        await using var server = await HubSpotMockServer.StartNew();

        server.Registry.CreateProperty("0-1", "increment_hits", "Increment Hits", "number", "number");
        var wf = server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Name = "Concurrent Increment",
            ObjectTypeId = "0-1",
            Enabled = true,
            AllowReEnrollment = true,
            Trigger = new WorkflowTrigger { EventTypes = [] },
            Actions =
            [
                new WorkflowAction
                {
                    Type = "INCREMENT_PROPERTY",
                    PropertyName = "increment_hits",
                    Amount = 1m
                }
            ]
        });

        var contact = server.Commands.CreateRecord("0-1", new Dictionary<string, string?>
        {
            ["email"] = "wf-inc-race@example.com",
            ["increment_hits"] = "0"
        }).Value!;

        const int concurrency = 20;
        using var barrier = new Barrier(concurrency);
        var tasks = Enumerable.Range(0, concurrency).Select(_ => Task.Run(() =>
        {
            barrier.SignalAndWait();
            return server.Workflows.EnrollManually(wf.Id, contact.Id);
        }, TestContext.Current.CancellationToken)).ToArray();

        var executions = await Task.WhenAll(tasks);
        executions.All(e => e is not null && e.Status == "Completed").ShouldBeTrue();

        var finalContact = server.Records.TryGet("0-1", contact.Id);
        finalContact.ShouldNotBeNull();
        finalContact.Properties["increment_hits"].ShouldBe(concurrency.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static bool TryCreateFileSymbolicLink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryCreateDirectoryLink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!OperatingSystem.IsWindows())
            {
                return false;
            }
        }

        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process is null)
            {
                return false;
            }

            process.WaitForExit(10_000);
            return process.ExitCode == 0 && Directory.Exists(linkPath);
        }
        catch
        {
            return false;
        }
    }
}
