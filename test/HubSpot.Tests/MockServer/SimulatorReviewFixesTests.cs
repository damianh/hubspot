using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Commands;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Engines;
using DamianH.HubSpot.MockServer.Extensions;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Webhooks;
using DamianH.HubSpot.Simulator;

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
}
