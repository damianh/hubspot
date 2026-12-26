using System.Text.Json;
using DamianH.HubSpot.MockServer.Commands;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Engines;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Repositories.List;

namespace DamianH.HubSpot.MockServer.Seeds;

public sealed record SeedPackInfo(string Name, string Description);

public sealed class SeedCatalog
{
    private readonly PortalConcurrencyGate _gate;
    private readonly PortalState _portal;
    private readonly ObjectTypeRegistry _registry;
    private readonly CommandBus _commands;
    private readonly CalculatedPropertyEngine _calcEngine;
    private readonly DynamicListEngine _listEngine;
    private readonly WorkflowEngine _workflows;
    private readonly ListRepository _listRepository;
    private readonly SimulatorClock _clock;

    internal SeedCatalog(
        PortalConcurrencyGate gate,
        PortalState portal,
        ObjectTypeRegistry registry,
        CommandBus commands,
        CalculatedPropertyEngine calcEngine,
        DynamicListEngine listEngine,
        WorkflowEngine workflows,
        ListRepository listRepository,
        SimulatorClock clock)
    {
        _gate = gate;
        _portal = portal;
        _registry = registry;
        _commands = commands;
        _calcEngine = calcEngine;
        _listEngine = listEngine;
        _workflows = workflows;
        _listRepository = listRepository;
        _clock = clock;
    }

    public IReadOnlyList<SeedPackInfo> ListSeeds() =>
    [
        new("saas-crm", "Full SaaS CRM demo portal: companies, contacts, deals, tickets, engagements, calculated/rollup properties, dynamic lists, and an active onboarding workflow."),
        new("minimal", "Lightweight portal with 1 company, 2 contacts, 1 deal, and 1 ticket."),
        new("empty", "Clean empty portal with default HubSpot schemas, properties, and pipelines.")
    ];

    public bool ApplySeed(string seedName)
    {
        var key = seedName.Trim().ToLowerInvariant();
        using var _ = _gate.EnterWrite();
        switch (key)
        {
            case "empty":
                _portal.Reset();
                return true;

            case "minimal":
                _portal.Reset();
                SeedMinimal();
                return true;

            case "saas-crm":
            case "saas":
            case "demo":
                _portal.Reset();
                SeedSaasCrm();
                return true;

            default:
                return false;
        }
    }

    private void SeedMinimal()
    {
        var attr = ChangeAttribution.Seed;
        var company = _commands.CreateRecord("companies", new Dictionary<string, string?>
        {
            ["name"] = "Acme Corp",
            ["domain"] = "acme.example.com",
            ["industry"] = "COMPUTER_SOFTWARE",
            ["city"] = "San Francisco",
            ["country"] = "United States"
        }, attribution: attr).Value!;

        var c1 = _commands.CreateRecord("contacts", new Dictionary<string, string?>
        {
            ["email"] = "ada@acme.example.com",
            ["firstname"] = "Ada",
            ["lastname"] = "Lovelace",
            ["jobtitle"] = "CTO",
            ["lifecyclestage"] = "customer",
            ["company"] = "Acme Corp"
        }, [new InlineAssociationInput(company.Id, 1, "HUBSPOT_DEFINED")], attr).Value!;

        _commands.CreateRecord("contacts", new Dictionary<string, string?>
        {
            ["email"] = "grace@acme.example.com",
            ["firstname"] = "Grace",
            ["lastname"] = "Hopper",
            ["jobtitle"] = "VP Engineering",
            ["lifecyclestage"] = "opportunity",
            ["company"] = "Acme Corp"
        }, [new InlineAssociationInput(company.Id, 1, "HUBSPOT_DEFINED")], attr);

        _commands.CreateRecord("deals", new Dictionary<string, string?>
        {
            ["dealname"] = "Acme Annual Enterprise Plan",
            ["amount"] = "48000",
            ["dealstage"] = "presentationscheduled",
            ["pipeline"] = "default",
            ["closedate"] = _clock.GetUtcNow().AddDays(30).ToString("O")
        }, [new InlineAssociationInput(company.Id, 5, "HUBSPOT_DEFINED"), new InlineAssociationInput(c1.Id, 3, "HUBSPOT_DEFINED")], attr);

        _commands.CreateRecord("tickets", new Dictionary<string, string?>
        {
            ["subject"] = "SSO SAML metadata setup",
            ["content"] = "Need assistance configuring Okta SAML SSO for Acme portal.",
            ["hs_pipeline"] = "0",
            ["hs_pipeline_stage"] = "1",
            ["hs_ticket_priority"] = "HIGH"
        }, [new InlineAssociationInput(c1.Id, 16, "HUBSPOT_DEFINED"), new InlineAssociationInput(company.Id, 26, "HUBSPOT_DEFINED")], attr);
    }

    private void SeedSaasCrm()
    {
        var attr = ChangeAttribution.Seed;

        // 1. Add calculated & rollup properties so the UI + API showcase reactive calculations
        _registry.CreateProperty(
            "deals",
            "weighted_amount",
            "Weighted Amount",
            "number",
            "calculation_equation",
            groupName: "dealinformation",
            description: "Calculated 50% weighted deal value",
            calculated: true,
            calculationFormula: "ROUND(amount * 0.5, 2)");

        _registry.CreateProperty(
            "companies",
            "total_deal_value",
            "Total Deal Value",
            "number",
            "calculation_equation",
            groupName: "companyinformation",
            description: "Rollup SUM of associated deal amounts",
            calculated: true,
            rollup: new RollupConfig
            {
                TargetObjectType = "deals",
                TargetProperty = "amount",
                Aggregation = "SUM"
            });

        // 2. Companies
        var acme = _commands.CreateRecord("companies", new Dictionary<string, string?>
        {
            ["name"] = "Acme Cloud Inc",
            ["domain"] = "acmecloud.example.com",
            ["industry"] = "COMPUTER_SOFTWARE",
            ["city"] = "San Francisco",
            ["state"] = "CA",
            ["country"] = "United States",
            ["numberofemployees"] = "420",
            ["annualrevenue"] = "38000000",
            ["lifecyclestage"] = "customer",
            ["hubspot_owner_id"] = "2"
        }, attribution: attr).Value!;

        var globex = _commands.CreateRecord("companies", new Dictionary<string, string?>
        {
            ["name"] = "Globex Manufacturing",
            ["domain"] = "globex.example.com",
            ["industry"] = "INDUSTRIAL_AUTOMATION",
            ["city"] = "Chicago",
            ["state"] = "IL",
            ["country"] = "United States",
            ["numberofemployees"] = "1250",
            ["annualrevenue"] = "125000000",
            ["lifecyclestage"] = "opportunity",
            ["hubspot_owner_id"] = "2"
        }, attribution: attr).Value!;

        var initech = _commands.CreateRecord("companies", new Dictionary<string, string?>
        {
            ["name"] = "Initech Financial",
            ["domain"] = "initech.example.com",
            ["industry"] = "FINANCIAL_SERVICES",
            ["city"] = "Austin",
            ["state"] = "TX",
            ["country"] = "United States",
            ["numberofemployees"] = "210",
            ["annualrevenue"] = "19000000",
            ["lifecyclestage"] = "lead",
            ["hubspot_owner_id"] = "1"
        }, attribution: attr).Value!;

        var northwind = _commands.CreateRecord("companies", new Dictionary<string, string?>
        {
            ["name"] = "Northwind BioLabs",
            ["domain"] = "northwindbio.example.com",
            ["industry"] = "BIOTECHNOLOGY",
            ["city"] = "Boston",
            ["state"] = "MA",
            ["country"] = "United States",
            ["numberofemployees"] = "680",
            ["annualrevenue"] = "64000000",
            ["lifecyclestage"] = "customer",
            ["hubspot_owner_id"] = "2"
        }, attribution: attr).Value!;

        // 3. Contacts
        var contacts = new List<Storage.CrmRecord>
        {
            _commands.CreateRecord("contacts", new Dictionary<string, string?>
            {
                ["email"] = "sarah.chen@acmecloud.example.com",
                ["firstname"] = "Sarah",
                ["lastname"] = "Chen",
                ["jobtitle"] = "VP of Engineering",
                ["phone"] = "+1-415-555-0101",
                ["company"] = "Acme Cloud Inc",
                ["lifecyclestage"] = "customer",
                ["hs_lead_status"] = "CONNECTED",
                ["hubspot_owner_id"] = "2"
            }, [new InlineAssociationInput(acme.Id, 1, "HUBSPOT_DEFINED")], attr).Value!,

            _commands.CreateRecord("contacts", new Dictionary<string, string?>
            {
                ["email"] = "marcus.vance@acmecloud.example.com",
                ["firstname"] = "Marcus",
                ["lastname"] = "Vance",
                ["jobtitle"] = "Platform Architect",
                ["phone"] = "+1-415-555-0102",
                ["company"] = "Acme Cloud Inc",
                ["lifecyclestage"] = "customer",
                ["hs_lead_status"] = "CONNECTED",
                ["hubspot_owner_id"] = "2"
            }, [new InlineAssociationInput(acme.Id, 1, "HUBSPOT_DEFINED")], attr).Value!,

            _commands.CreateRecord("contacts", new Dictionary<string, string?>
            {
                ["email"] = "hank.scorpio@globex.example.com",
                ["firstname"] = "Hank",
                ["lastname"] = "Scorpio",
                ["jobtitle"] = "Chief Operating Officer",
                ["phone"] = "+1-312-555-0140",
                ["company"] = "Globex Manufacturing",
                ["lifecyclestage"] = "opportunity",
                ["hs_lead_status"] = "IN_PROGRESS",
                ["hubspot_owner_id"] = "2"
            }, [new InlineAssociationInput(globex.Id, 1, "HUBSPOT_DEFINED")], attr).Value!,

            _commands.CreateRecord("contacts", new Dictionary<string, string?>
            {
                ["email"] = "elena.rostova@globex.example.com",
                ["firstname"] = "Elena",
                ["lastname"] = "Rostova",
                ["jobtitle"] = "Director of IT",
                ["phone"] = "+1-312-555-0144",
                ["company"] = "Globex Manufacturing",
                ["lifecyclestage"] = "opportunity",
                ["hs_lead_status"] = "OPEN_DEAL",
                ["hubspot_owner_id"] = "2"
            }, [new InlineAssociationInput(globex.Id, 1, "HUBSPOT_DEFINED")], attr).Value!,

            _commands.CreateRecord("contacts", new Dictionary<string, string?>
            {
                ["email"] = "peter.gibbons@initech.example.com",
                ["firstname"] = "Peter",
                ["lastname"] = "Gibbons",
                ["jobtitle"] = "Engineering Manager",
                ["phone"] = "+1-512-555-0190",
                ["company"] = "Initech Financial",
                ["lifecyclestage"] = "marketingqualifiedlead",
                ["hs_lead_status"] = "NEW",
                ["hubspot_owner_id"] = "1"
            }, [new InlineAssociationInput(initech.Id, 1, "HUBSPOT_DEFINED")], attr).Value!,

            _commands.CreateRecord("contacts", new Dictionary<string, string?>
            {
                ["email"] = "priya.nair@northwindbio.example.com",
                ["firstname"] = "Priya",
                ["lastname"] = "Nair",
                ["jobtitle"] = "Head of RevOps",
                ["phone"] = "+1-617-555-0188",
                ["company"] = "Northwind BioLabs",
                ["lifecyclestage"] = "customer",
                ["hs_lead_status"] = "CONNECTED",
                ["hubspot_owner_id"] = "2"
            }, [new InlineAssociationInput(northwind.Id, 1, "HUBSPOT_DEFINED")], attr).Value!,

            _commands.CreateRecord("contacts", new Dictionary<string, string?>
            {
                ["email"] = "david.kim@northwindbio.example.com",
                ["firstname"] = "David",
                ["lastname"] = "Kim",
                ["jobtitle"] = "Security Lead",
                ["phone"] = "+1-617-555-0189",
                ["company"] = "Northwind BioLabs",
                ["lifecyclestage"] = "customer",
                ["hs_lead_status"] = "CONNECTED",
                ["hubspot_owner_id"] = "3"
            }, [new InlineAssociationInput(northwind.Id, 1, "HUBSPOT_DEFINED")], attr).Value!,

            _commands.CreateRecord("contacts", new Dictionary<string, string?>
            {
                ["email"] = "amara.okafor@initech.example.com",
                ["firstname"] = "Amara",
                ["lastname"] = "Okafor",
                ["jobtitle"] = "VP Finance",
                ["phone"] = "+1-512-555-0199",
                ["company"] = "Initech Financial",
                ["lifecyclestage"] = "salesqualifiedlead",
                ["hs_lead_status"] = "OPEN",
                ["hubspot_owner_id"] = "1"
            }, [new InlineAssociationInput(initech.Id, 1, "HUBSPOT_DEFINED")], attr).Value!
        };

        // 4. Deals across pipeline stages
        var now = _clock.GetUtcNow();
        _commands.CreateRecord("deals", new Dictionary<string, string?>
        {
            ["dealname"] = "Acme Cloud - Platform Expansion",
            ["amount"] = "85000",
            ["dealstage"] = "closedwon",
            ["pipeline"] = "default",
            ["closedate"] = now.AddDays(-12).ToString("O"),
            ["hubspot_owner_id"] = "2",
            ["description"] = "Multi-year Enterprise seat expansion + dedicated EU cluster."
        }, [new InlineAssociationInput(acme.Id, 5, "HUBSPOT_DEFINED"), new InlineAssociationInput(contacts[0].Id, 3, "HUBSPOT_DEFINED")], attr);

        _commands.CreateRecord("deals", new Dictionary<string, string?>
        {
            ["dealname"] = "Acme Cloud - Analytics Add-On",
            ["amount"] = "24000",
            ["dealstage"] = "contractsent",
            ["pipeline"] = "default",
            ["closedate"] = now.AddDays(10).ToString("O"),
            ["hubspot_owner_id"] = "2",
            ["description"] = "Redlines finalized with legal."
        }, [new InlineAssociationInput(acme.Id, 5, "HUBSPOT_DEFINED"), new InlineAssociationInput(contacts[1].Id, 3, "HUBSPOT_DEFINED")], attr);

        _commands.CreateRecord("deals", new Dictionary<string, string?>
        {
            ["dealname"] = "Globex Global CRM Rollout",
            ["amount"] = "140000",
            ["dealstage"] = "decisionmakerboughtin",
            ["pipeline"] = "default",
            ["closedate"] = now.AddDays(25).ToString("O"),
            ["hubspot_owner_id"] = "2",
            ["description"] = "Executive sponsor approved pilot scope for 600 reps."
        }, [new InlineAssociationInput(globex.Id, 5, "HUBSPOT_DEFINED"), new InlineAssociationInput(contacts[2].Id, 3, "HUBSPOT_DEFINED")], attr);

        _commands.CreateRecord("deals", new Dictionary<string, string?>
        {
            ["dealname"] = "Initech Starter Tier",
            ["amount"] = "18500",
            ["dealstage"] = "qualifiedtobuy",
            ["pipeline"] = "default",
            ["closedate"] = now.AddDays(40).ToString("O"),
            ["hubspot_owner_id"] = "1",
            ["description"] = "Technical discovery complete; demo scheduled."
        }, [new InlineAssociationInput(initech.Id, 5, "HUBSPOT_DEFINED"), new InlineAssociationInput(contacts[4].Id, 3, "HUBSPOT_DEFINED")], attr);

        _commands.CreateRecord("deals", new Dictionary<string, string?>
        {
            ["dealname"] = "Northwind BioLabs Renewal 2026",
            ["amount"] = "96000",
            ["dealstage"] = "presentationscheduled",
            ["pipeline"] = "default",
            ["closedate"] = now.AddDays(18).ToString("O"),
            ["hubspot_owner_id"] = "2",
            ["description"] = "QBR + 24-month renewal proposal."
        }, [new InlineAssociationInput(northwind.Id, 5, "HUBSPOT_DEFINED"), new InlineAssociationInput(contacts[5].Id, 3, "HUBSPOT_DEFINED")], attr);

        _commands.CreateRecord("deals", new Dictionary<string, string?>
        {
            ["dealname"] = "Initech Sandbox Evaluation",
            ["amount"] = "9500",
            ["dealstage"] = "appointmentscheduled",
            ["pipeline"] = "default",
            ["closedate"] = now.AddDays(55).ToString("O"),
            ["hubspot_owner_id"] = "1"
        }, [new InlineAssociationInput(initech.Id, 5, "HUBSPOT_DEFINED"), new InlineAssociationInput(contacts[7].Id, 3, "HUBSPOT_DEFINED")], attr);

        // 5. Support Tickets
        _commands.CreateRecord("tickets", new Dictionary<string, string?>
        {
            ["subject"] = "Webhook v3 signature verification mismatch on retries",
            ["content"] = "Customer reports intermittent 401 when verifying X-HubSpot-Signature-v3 behind reverse proxy.",
            ["hs_pipeline"] = "0",
            ["hs_pipeline_stage"] = "1",
            ["hs_ticket_priority"] = "URGENT",
            ["hubspot_owner_id"] = "3"
        }, [new InlineAssociationInput(contacts[1].Id, 16, "HUBSPOT_DEFINED"), new InlineAssociationInput(acme.Id, 26, "HUBSPOT_DEFINED")], attr);

        _commands.CreateRecord("tickets", new Dictionary<string, string?>
        {
            ["subject"] = "Increase custom object schema limit for BioLabs",
            ["content"] = "Requesting quota bump from 10 to 25 custom objects for clinical trial tracking.",
            ["hs_pipeline"] = "0",
            ["hs_pipeline_stage"] = "2",
            ["hs_ticket_priority"] = "HIGH",
            ["hubspot_owner_id"] = "3"
        }, [new InlineAssociationInput(contacts[5].Id, 16, "HUBSPOT_DEFINED"), new InlineAssociationInput(northwind.Id, 26, "HUBSPOT_DEFINED")], attr);

        _commands.CreateRecord("tickets", new Dictionary<string, string?>
        {
            ["subject"] = "SAML SSO certificate rotation",
            ["content"] = "Need to upload updated IdP signing certificate before expiry next Friday.",
            ["hs_pipeline"] = "0",
            ["hs_pipeline_stage"] = "3",
            ["hs_ticket_priority"] = "MEDIUM",
            ["hubspot_owner_id"] = "3"
        }, [new InlineAssociationInput(contacts[6].Id, 16, "HUBSPOT_DEFINED"), new InlineAssociationInput(northwind.Id, 26, "HUBSPOT_DEFINED")], attr);

        _commands.CreateRecord("tickets", new Dictionary<string, string?>
        {
            ["subject"] = "CSV import failing on semicolon multi-select values",
            ["content"] = "Exported spreadsheet uses comma instead of semicolon delimiter.",
            ["hs_pipeline"] = "0",
            ["hs_pipeline_stage"] = "4",
            ["hs_ticket_priority"] = "LOW",
            ["hubspot_owner_id"] = "3"
        }, [new InlineAssociationInput(contacts[3].Id, 16, "HUBSPOT_DEFINED"), new InlineAssociationInput(globex.Id, 26, "HUBSPOT_DEFINED")], attr);

        // 6. Engagements (Notes & Tasks)
        _commands.CreateRecord("notes", new Dictionary<string, string?>
        {
            ["hs_note_body"] = "Executive sponsor Sarah Chen confirmed rollout timeline for Q3. Follow up on SSO security checklist.",
            ["hs_timestamp"] = now.AddHours(-4).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)
        }, [new InlineAssociationInput(contacts[0].Id, 202, "HUBSPOT_DEFINED"), new InlineAssociationInput(acme.Id, 190, "HUBSPOT_DEFINED")], attr);

        _commands.CreateRecord("tasks", new Dictionary<string, string?>
        {
            ["hs_task_subject"] = "Send enterprise SLA redlines to Hank Scorpio",
            ["hs_task_body"] = "Include updated uptime guarantee and regional residency appendix.",
            ["hs_task_status"] = "NOT_STARTED",
            ["hs_task_priority"] = "HIGH",
            ["hs_timestamp"] = now.AddDays(2).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)
        }, [new InlineAssociationInput(contacts[2].Id, 204, "HUBSPOT_DEFINED")], attr);

        // 7. Dynamic Lists
        var activeCustomers = _listRepository.CreateList(new ListDefinition
        {
            Name = "Active Customers",
            ObjectTypeId = "0-1",
            ProcessingType = "DYNAMIC",
            FilterBranch = JsonSerializer.SerializeToElement(new
            {
                filterBranchType = "AND",
                filters = new[]
                {
                    new { property = "lifecyclestage", operation = new { @operator = "IS_EQUAL_TO", value = "customer" } }
                }
            })
        });
        if (activeCustomers.Id is not null) _listEngine.EvaluateList(activeCustomers.Id);

        var highValueDeals = _listRepository.CreateList(new ListDefinition
        {
            Name = "Enterprise Deals ($50k+)",
            ObjectTypeId = "0-3",
            ProcessingType = "DYNAMIC",
            FilterBranch = JsonSerializer.SerializeToElement(new
            {
                filterBranchType = "AND",
                filters = new[]
                {
                    new { property = "amount", operation = new { @operator = "IS_GREATER_THAN_OR_EQUAL_TO", value = "50000" } }
                }
            })
        });
        if (highValueDeals.Id is not null) _listEngine.EvaluateList(highValueDeals.Id);

        // 8. Active Workflow
        _workflows.CreateWorkflow(new WorkflowDefinition
        {
            Name = "Closed-Won Deal Onboarding",
            ObjectTypeId = "0-3",
            Enabled = true,
            AllowReEnrollment = false,
            Trigger = new WorkflowTrigger
            {
                EventTypes = ["record.propertyChanged"],
                FilterGroups = [new QueryFilterGroup([new QueryFilter("dealstage", "EQ", "closedwon")])]
            },
            Actions =
            [
                new WorkflowAction
                {
                    Type = "CREATE_TASK",
                    Subject = "Kickoff onboarding for {{dealname}}",
                    AssociateWithEnrolled = true
                },
                new WorkflowAction
                {
                    Type = "SEND_EMAIL",
                    Subject = "Welcome aboard - {{dealname}}",
                    ToProperty = "dealname"
                }
            ]
        });

        // Recalculate any rollups to be 100% synced
        _calcEngine.RecalculateAllForProperty("companies", "total_deal_value");
    }
}
