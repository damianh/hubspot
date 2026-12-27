using System.Net.Http.Json;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Engines;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Registry;

namespace DamianH.HubSpot.MockServer;

public class SimulatorPhase4EnginesTests
{
    [Fact]
    public async Task Calculated_formula_and_cross_object_rollup_recalculate_reactively()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        // Formula property on deals: weighted_value = amount * 0.5
        (await http.PostAsJsonAsync("/crm/v3/properties/deals", new
        {
            name = "weighted_value",
            label = "Weighted Value",
            type = "number",
            fieldType = "calculation_equation",
            calculated = true,
            calculationFormula = "ROUND(amount * 0.5, 2)"
        })).EnsureSuccessStatusCode();

        // Rollup property on companies: total_deal_amount = SUM(deals.amount)
        (await http.PostAsJsonAsync("/crm/v3/properties/companies", new
        {
            name = "total_deal_amount",
            label = "Total Deal Amount",
            type = "number",
            fieldType = "calculation_equation",
            calculated = true,
            rollup = new
            {
                targetObjectType = "deals",
                targetProperty = "amount",
                aggregation = "SUM"
            }
        })).EnsureSuccessStatusCode();

        var companyId = (await (await http.PostAsJsonAsync("/crm/v3/objects/companies", new
        {
            properties = new { name = "Acme Corp" }
        })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        // Create deal associated to company (typeId 5 = deal_to_company)
        var deal1Resp = await http.PostAsJsonAsync("/crm/v3/objects/deals", new
        {
            properties = new { dealname = "Deal 1", amount = "1000" },
            associations = new[]
            {
                new
                {
                    to = new { id = companyId },
                    types = new[] { new { associationCategory = "HUBSPOT_DEFINED", associationTypeId = 5 } }
                }
            }
        });
        deal1Resp.EnsureSuccessStatusCode();
        var deal1Json = await deal1Resp.Content.ReadFromJsonAsync<JsonElement>();
        var deal1Id = deal1Json.GetProperty("id").GetString()!;
        deal1Json.GetProperty("properties").GetProperty("weighted_value").GetString().ShouldBe("500");

        // Company rollup automatically reflects Deal 1
        var company1 = server.Records.TryGet("0-2", companyId)!;
        company1.Properties["total_deal_amount"].ShouldBe("1000");

        // Add Deal 2 -> rollup updates to 3500
        await http.PostAsJsonAsync("/crm/v3/objects/deals", new
        {
            properties = new { dealname = "Deal 2", amount = "2500" },
            associations = new[]
            {
                new
                {
                    to = new { id = companyId },
                    types = new[] { new { associationCategory = "HUBSPOT_DEFINED", associationTypeId = 5 } }
                }
            }
        });
        server.Records.TryGet("0-2", companyId)!.Properties["total_deal_amount"].ShouldBe("3500");

        // Update Deal 1 amount -> both weighted_value and company rollup update
        (await http.PatchAsJsonAsync($"/crm/v3/objects/deals/{deal1Id}", new
        {
            properties = new { amount = "2000" }
        })).EnsureSuccessStatusCode();

        server.Records.TryGet("0-3", deal1Id)!.Properties["weighted_value"].ShouldBe("1000");
        server.Records.TryGet("0-2", companyId)!.Properties["total_deal_amount"].ShouldBe("4500");
    }

    [Fact]
    public async Task Dynamic_list_auto_updates_memberships_on_record_create_update_and_delete()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var c1 = (await (await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "lead@example.com", lifecyclestage = "lead" }
        })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        var c2 = (await (await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
        {
            properties = new { email = "cust@example.com", lifecyclestage = "customer" }
        })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        // Create DYNAMIC list matching lifecyclestage == customer
        var listResp = await http.PostAsJsonAsync("/crm/v3/lists/", new
        {
            name = "Active Customers",
            objectTypeId = "0-1",
            processingType = "DYNAMIC",
            filterBranch = new
            {
                filterBranchType = "AND",
                filters = new[]
                {
                    new
                    {
                        property = "lifecyclestage",
                        operation = new { @operator = "IS_EQUAL_TO", value = "customer" }
                    }
                }
            }
        });
        listResp.EnsureSuccessStatusCode();
        var listId = (await listResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("listId").GetString()!;

        // Initial evaluation contains only c2
        var members1 = await http.GetFromJsonAsync<JsonElement>($"/crm/v3/lists/{listId}/memberships");
        var ids1 = members1.GetProperty("results").EnumerateArray().Select(e => e.GetString()!).ToList();
        ids1.ShouldBe([c2]);

        // Promote c1 to customer -> automatically enters dynamic list
        await http.PatchAsJsonAsync($"/crm/v3/objects/contacts/{c1}", new
        {
            properties = new { lifecyclestage = "customer" }
        });
        var members2 = await http.GetFromJsonAsync<JsonElement>($"/crm/v3/lists/{listId}/memberships");
        var ids2 = members2.GetProperty("results").EnumerateArray().Select(e => e.GetString()!).ToList();
        ids2.ShouldContain(c1);
        ids2.ShouldContain(c2);

        // Delete c2 -> automatically removed from dynamic list
        await http.DeleteAsync($"/crm/v3/objects/contacts/{c2}");
        var members3 = await http.GetFromJsonAsync<JsonElement>($"/crm/v3/lists/{listId}/memberships");
        var ids3 = members3.GetProperty("results").EnumerateArray().Select(e => e.GetString()!).ToList();
        ids3.ShouldBe([c1]);
    }

    [Fact]
    public async Task WorkflowEngine_executes_triggers_delays_branching_and_actions_deterministically()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        server.Clock.Freeze(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

        server.Workflows.CreateWorkflow(new WorkflowDefinition
        {
            Name = "Enterprise Deal Onboarding",
            ObjectTypeId = "deals",
            Enabled = true,
            Trigger = new WorkflowTrigger
            {
                EventTypes = ["record.created", "record.propertyChanged"],
                FilterGroups =
                [
                    new QueryFilterGroup([new QueryFilter("dealstage", "EQ", "closedwon")])
                ]
            },
            Actions =
            [
                new WorkflowAction
                {
                    Type = "CREATE_TASK",
                    Subject = "Onboard {{dealname}}",
                    AssociateWithEnrolled = true
                },
                new WorkflowAction
                {
                    Type = "DELAY",
                    DelaySeconds = 3600
                },
                new WorkflowAction
                {
                    Type = "BRANCH",
                    BranchFilterGroups =
                    [
                        new QueryFilterGroup([new QueryFilter("amount", "GTE", "10000")])
                    ],
                    ThenActions =
                    [
                        new WorkflowAction
                        {
                            Type = "SET_PROPERTY",
                            PropertyName = "description",
                            Value = "VIP follow-up sent for {{dealname}}"
                        }
                    ],
                    ElseActions =
                    [
                        new WorkflowAction
                        {
                            Type = "SET_PROPERTY",
                            PropertyName = "description",
                            Value = "Standard follow-up for {{dealname}}"
                        }
                    ]
                }
            ]
        });

        var dealId = (await (await http.PostAsJsonAsync("/crm/v3/objects/deals", new
        {
            properties = new { dealname = "Mega Corp", amount = "25000", dealstage = "closedwon" }
        })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        // Task created immediately, execution paused at DELAY
        var tasks = server.Records.GetAll("0-27");
        tasks.Count.ShouldBe(1);
        tasks[0].Properties["hs_task_subject"].ShouldBe("Onboard Mega Corp");

        var execsBefore = server.Workflows.GetExecutions();
        execsBefore.Count.ShouldBe(1);
        execsBefore[0].Status.ShouldBe("WaitingDelay");
        server.Records.TryGet("0-3", dealId)!.Properties.ContainsKey("description").ShouldBeFalse();

        // Advance clock by 30 minutes -> still waiting
        server.Clock.Advance(TimeSpan.FromMinutes(30));
        server.Workflows.GetExecutions()[0].Status.ShouldBe("WaitingDelay");

        // Advance another 35 minutes -> delay fires, BRANCH(THEN) sets description
        server.Clock.Advance(TimeSpan.FromMinutes(35));
        server.Workflows.GetExecutions()[0].Status.ShouldBe("Completed");
        server.Records.TryGet("0-3", dealId)!.Properties["description"].ShouldBe("VIP follow-up sent for Mega Corp");
    }
}
