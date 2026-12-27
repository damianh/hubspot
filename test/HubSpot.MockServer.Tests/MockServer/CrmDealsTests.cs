using DamianH.HubSpot.KiotaClient.V3.CRM.Deals;
using DamianH.HubSpot.KiotaClient.V3.CRM.Deals.Models;
using DamianH.HubSpot.KiotaClient.V3.CRM.Models;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;

namespace DamianH.HubSpot.MockServer;

public class CrmDealsTests : IAsyncLifetime
{
    private readonly ITestOutputHelper _outputHelper = TestContext.Current.TestOutputHelper!;
    private HubSpotMockServer _server = null!;
    private HubSpotCRMDealsClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _server = await HubSpotMockServer.StartNew();
        _outputHelper.WriteLine(_server.Uri.ToString());

        var authenticationProvider = new AnonymousAuthenticationProvider();
        var requestAdapter = new HttpClientRequestAdapter(authenticationProvider)
        {
            BaseUrl = _server.Uri.ToString()
        };
        _client = new HubSpotCRMDealsClient(requestAdapter);
    }

    [Fact]
    public async Task V3_Can_create_Deal()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "dealname", "Acme Enterprise" },
                    { "amount", "50000" },
                    { "dealstage", "appointmentscheduled" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.ZeroThree.PostAsync(input);
        var deal = created!;

        deal.ShouldNotBeNull();
        deal.Id.ShouldNotBeNullOrEmpty();
        deal.Properties.ShouldNotBeNull();
        deal.Properties.AdditionalData.ShouldContainKeyAndValue("dealname", "Acme Enterprise");
        deal.Properties.AdditionalData.ShouldContainKeyAndValue("amount", "50000");
        deal.Properties.AdditionalData.ShouldContainKeyAndValue("dealstage", "appointmentscheduled");
        deal.CreatedAt.ShouldNotBeNull();
        deal.UpdatedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task V3_Can_get_Deal_with_no_properties()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "dealname", "Jane Deal" },
                    { "amount", "12000" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.ZeroThree.PostAsync(input);
        var DealId = created!.Id!;

        var retrieved = await _client.Crm.V3.Objects.ZeroThree[DealId].GetAsync();

        retrieved.ShouldNotBeNull();
        retrieved.Id.ShouldBe(DealId);
        retrieved.Properties.ShouldNotBeNull();
        retrieved.Properties.AdditionalData.Count.ShouldBe(2);
    }

    [Fact]
    public async Task V3_Can_get_Deal_with_specified_properties()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "dealname", "Bob Deal" },
                    { "amount", "15000" },
                    { "description", "Annual renewal" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.ZeroThree.PostAsync(input);
        var DealId = created!.Id!;

        var retrieved = await _client.Crm.V3.Objects.ZeroThree[DealId].GetAsync(config =>
        {
            config.QueryParameters.Properties = ["dealname", "amount"];
        });

        retrieved.ShouldNotBeNull();
        retrieved.Id.ShouldBe(DealId);
        retrieved.Properties.ShouldNotBeNull();
        retrieved.Properties.AdditionalData.Count.ShouldBe(2);
        retrieved.Properties.AdditionalData.ShouldContainKeyAndValue("dealname", "Bob Deal");
        retrieved.Properties.AdditionalData.ShouldContainKeyAndValue("amount", "15000");
        retrieved.Properties.AdditionalData.ContainsKey("description").ShouldBeFalse();
    }

    [Fact]
    public async Task V3_Can_update_Deal_with_changed_property()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "dealname", "Alice Deal" },
                    { "amount", "20000" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.ZeroThree.PostAsync(input);
        var DealId = created!.Id!;

        var updateInput = new SimplePublicObjectInput
        {
            Properties = new SimplePublicObjectInput_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "amount", "25000" }
                }
            }
        };

        var updated = await _client.Crm.V3.Objects.ZeroThree[DealId].PatchAsync(updateInput);

        updated.ShouldNotBeNull();
        updated.Id.ShouldBe(DealId);
        updated.Properties.ShouldNotBeNull();
        updated.Properties.AdditionalData.ShouldContainKeyAndValue("amount", "25000");
        updated.Properties.AdditionalData.ShouldContainKeyAndValue("dealname", "Alice Deal");
        updated.UpdatedAt.ShouldNotBe(updated.CreatedAt);
    }

    [Fact]
    public async Task V3_Can_update_Deal_with_new_property()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "dealname", "Charlie Deal" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.ZeroThree.PostAsync(input);
        var dealId = created!.Id!;

        var updateInput = new SimplePublicObjectInput
        {
            Properties = new SimplePublicObjectInput_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "description", "Strategic account" }
                }
            }
        };

        var updated = await _client.Crm.V3.Objects.ZeroThree[dealId].PatchAsync(updateInput);

        updated.ShouldNotBeNull();
        updated.Id.ShouldBe(dealId);
        updated.Properties.ShouldNotBeNull();
        updated.Properties.AdditionalData.ShouldContainKeyAndValue("dealname", "Charlie Deal");
        updated.Properties.AdditionalData.ShouldContainKeyAndValue("description", "Strategic account");
    }

    [Fact]
    public async Task V3_Can_list_Deals()
    {
        var input1 = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "dealname", "Deal One" }
                }
            }
        };
        var input2 = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "dealname", "Deal Two" }
                }
            }
        };

        await _client.Crm.V3.Objects.ZeroThree.PostAsync(input1);
        await _client.Crm.V3.Objects.ZeroThree.PostAsync(input2);

        var list = await _client.Crm.V3.Objects.ZeroThree.GetAsync(config =>
        {
            config.QueryParameters.Properties = ["dealname"];
        });

        list.ShouldNotBeNull();
        list.Results.ShouldNotBeNull();
        list.Results.Count.ShouldBeGreaterThanOrEqualTo(2);
        list.Results.Any(c => c.Properties?.AdditionalData["dealname"] as string == "Deal One").ShouldBeTrue();
        list.Results.Any(c => c.Properties?.AdditionalData["dealname"] as string == "Deal Two").ShouldBeTrue();
    }

    [Fact]
    public async Task V3_Can_list_Deals_with_paging()
    {
        for (var i = 0; i < 15; i++)
        {
            var input = new SimplePublicObjectInputForCreate
            {
                Properties = new SimplePublicObjectInputForCreate_properties
                {
                    AdditionalData = new Dictionary<string, object>
                    {
                        { "dealname", $"Deal {i}" }
                    }
                }
            };
            await _client.Crm.V3.Objects.ZeroThree.PostAsync(input);
        }

        var page1 = await _client.Crm.V3.Objects.ZeroThree.GetAsync(config =>
        {
            config.QueryParameters.Limit = 10;
        });

        page1.ShouldNotBeNull();
        page1.Results.ShouldNotBeNull();
        page1.Results.Count.ShouldBe(10);
        page1.Paging.ShouldNotBeNull();
        page1.Paging.Next.ShouldNotBeNull();

        var page2 = await _client.Crm.V3.Objects.ZeroThree.GetAsync(config =>
        {
            config.QueryParameters.Limit = 10;
            config.QueryParameters.After = page1.Paging.Next.After;
        });

        page2.ShouldNotBeNull();
        page2.Results.ShouldNotBeNull();
        page2.Results.Count.ShouldBeGreaterThanOrEqualTo(5);
    }

    [Fact]
    public async Task V3_Can_archive_Deal()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "dealname", "Deal To Archive" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.ZeroThree.PostAsync(input);
        var DealId = created!.Id!;

        await _client.Crm.V3.Objects.ZeroThree[DealId].DeleteAsync();

        var exception = await Should.ThrowAsync<Exception>(async () =>
        {
            await _client.Crm.V3.Objects.ZeroThree[DealId].GetAsync();
        });
    }

    [Fact]
    public async Task V3_Can_list_archived_Deals()
    {
        var input1 = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "dealname", "Archived Deal 1" }
                }
            }
        };
        var input2 = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "dealname", "Archived Deal 2" }
                }
            }
        };

        var created1 = await _client.Crm.V3.Objects.ZeroThree.PostAsync(input1);
        var created2 = await _client.Crm.V3.Objects.ZeroThree.PostAsync(input2);

        await _client.Crm.V3.Objects.ZeroThree[created1!.Id!].DeleteAsync();
        await _client.Crm.V3.Objects.ZeroThree[created2!.Id!].DeleteAsync();

        var archivedList = await _client.Crm.V3.Objects.ZeroThree.GetAsync(config =>
        {
            config.QueryParameters.Archived = true;
            config.QueryParameters.Properties = ["dealname"];
        });

        archivedList.ShouldNotBeNull();
        archivedList.Results.ShouldNotBeNull();
        archivedList.Results.Count.ShouldBeGreaterThanOrEqualTo(2);
        archivedList.Results.Any(c => c.Properties?.AdditionalData["dealname"] as string == "Archived Deal 1").ShouldBeTrue();
        archivedList.Results.Any(c => c.Properties?.AdditionalData["dealname"] as string == "Archived Deal 2").ShouldBeTrue();
    }

    public ValueTask DisposeAsync() => _server.DisposeAsync();
}
