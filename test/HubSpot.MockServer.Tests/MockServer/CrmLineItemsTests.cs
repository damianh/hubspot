using DamianH.HubSpot.KiotaClient.V3.CRM.LineItems;
using DamianH.HubSpot.KiotaClient.V3.CRM.LineItems.Models;
using DamianH.HubSpot.KiotaClient.V3.CRM.Models;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;

namespace DamianH.HubSpot.MockServer;

public class CrmLineItemsTests : IAsyncLifetime
{
    private readonly ITestOutputHelper _outputHelper = TestContext.Current.TestOutputHelper!;
    private HubSpotMockServer _server = null!;
    private HubSpotCRMLineItemsClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _server = await HubSpotMockServer.StartNew();
        _outputHelper.WriteLine(_server.Uri.ToString());

        var authenticationProvider = new AnonymousAuthenticationProvider();
        var requestAdapter = new HttpClientRequestAdapter(authenticationProvider)
        {
            BaseUrl = _server.Uri.ToString()
        };
        _client = new HubSpotCRMLineItemsClient(requestAdapter);
    }

    [Fact]
    public async Task V3_Can_create_LineItem()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "name", "Enterprise Seat" },
                    { "price", "99" },
                    { "quantity", "10" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.Line_items.PostAsync(input);
        var LineItem = created!;

        LineItem.ShouldNotBeNull();
        LineItem.Id.ShouldNotBeNullOrEmpty();
        LineItem.Properties.ShouldNotBeNull();
        LineItem.Properties.AdditionalData.ShouldContainKeyAndValue("name", "Enterprise Seat");
        LineItem.Properties.AdditionalData.ShouldContainKeyAndValue("price", "99");
        LineItem.Properties.AdditionalData.ShouldContainKeyAndValue("quantity", "10");
        LineItem.CreatedAt.ShouldNotBeNull();
        LineItem.UpdatedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task V3_Can_get_LineItem_with_no_properties()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "name", "Pro Plan" },
                    { "price", "49" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.Line_items.PostAsync(input);
        var LineItemId = created!.Id!;

        var retrieved = await _client.Crm.V3.Objects.Line_items[LineItemId].GetAsync();

        retrieved.ShouldNotBeNull();
        retrieved.Id.ShouldBe(LineItemId);
        retrieved.Properties.ShouldNotBeNull();
        retrieved.Properties.AdditionalData.Count.ShouldBe(2);
    }

    [Fact]
    public async Task V3_Can_get_LineItem_with_specified_properties()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "name", "Addon Pack" },
                    { "price", "19" },
                    { "description", "Monthly addon" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.Line_items.PostAsync(input);
        var LineItemId = created!.Id!;

        var retrieved = await _client.Crm.V3.Objects.Line_items[LineItemId].GetAsync(config =>
        {
            config.QueryParameters.Properties = ["name", "price"];
        });

        retrieved.ShouldNotBeNull();
        retrieved.Id.ShouldBe(LineItemId);
        retrieved.Properties.ShouldNotBeNull();
        retrieved.Properties.AdditionalData.Count.ShouldBe(2);
        retrieved.Properties.AdditionalData.ShouldContainKeyAndValue("name", "Addon Pack");
        retrieved.Properties.AdditionalData.ShouldContainKeyAndValue("price", "19");
        retrieved.Properties.AdditionalData.ContainsKey("description").ShouldBeFalse();
    }

    [Fact]
    public async Task V3_Can_update_LineItem_with_changed_property()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "name", "Starter Seat" },
                    { "price", "29" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.Line_items.PostAsync(input);
        var LineItemId = created!.Id!;

        var updateInput = new SimplePublicObjectInput
        {
            Properties = new SimplePublicObjectInput_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "price", "39" }
                }
            }
        };

        var updated = await _client.Crm.V3.Objects.Line_items[LineItemId].PatchAsync(updateInput);

        updated.ShouldNotBeNull();
        updated.Id.ShouldBe(LineItemId);
        updated.Properties.ShouldNotBeNull();
        updated.Properties.AdditionalData.ShouldContainKeyAndValue("price", "39");
        updated.Properties.AdditionalData.ShouldContainKeyAndValue("name", "Starter Seat");
        updated.UpdatedAt.ShouldNotBe(updated.CreatedAt);
    }

    [Fact]
    public async Task V3_Can_update_LineItem_with_new_property()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "name", "Support Package" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.Line_items.PostAsync(input);
        var LineItemId = created!.Id!;

        var updateInput = new SimplePublicObjectInput
        {
            Properties = new SimplePublicObjectInput_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "description", "24/7 SLA" }
                }
            }
        };

        var updated = await _client.Crm.V3.Objects.Line_items[LineItemId].PatchAsync(updateInput);

        updated.ShouldNotBeNull();
        updated.Id.ShouldBe(LineItemId);
        updated.Properties.ShouldNotBeNull();
        updated.Properties.AdditionalData.ShouldContainKeyAndValue("name", "Support Package");
        updated.Properties.AdditionalData.ShouldContainKeyAndValue("description", "24/7 SLA");
    }

    [Fact]
    public async Task V3_Can_list_LineItems()
    {
        var input1 = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "name", "LineItem 1" }
                }
            }
        };
        var input2 = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "name", "LineItem 2" }
                }
            }
        };

        await _client.Crm.V3.Objects.Line_items.PostAsync(input1);
        await _client.Crm.V3.Objects.Line_items.PostAsync(input2);

        var list = await _client.Crm.V3.Objects.Line_items.GetAsync(config =>
        {
            config.QueryParameters.Properties = ["name"];
        });

        list.ShouldNotBeNull();
        list.Results.ShouldNotBeNull();
        list.Results.Count.ShouldBeGreaterThanOrEqualTo(2);
        list.Results.Any(c => c.Properties?.AdditionalData["name"] as string == "LineItem 1").ShouldBeTrue();
        list.Results.Any(c => c.Properties?.AdditionalData["name"] as string == "LineItem 2").ShouldBeTrue();
    }

    [Fact]
    public async Task V3_Can_list_LineItems_with_paging()
    {
        for (var i = 0; i < 15; i++)
        {
            var input = new SimplePublicObjectInputForCreate
            {
                Properties = new SimplePublicObjectInputForCreate_properties
                {
                    AdditionalData = new Dictionary<string, object>
                    {
                        { "name", $"LineItem {i}" }
                    }
                }
            };
            await _client.Crm.V3.Objects.Line_items.PostAsync(input);
        }

        var page1 = await _client.Crm.V3.Objects.Line_items.GetAsync(config =>
        {
            config.QueryParameters.Limit = 10;
        });

        page1.ShouldNotBeNull();
        page1.Results.ShouldNotBeNull();
        page1.Results.Count.ShouldBe(10);
        page1.Paging.ShouldNotBeNull();
        page1.Paging.Next.ShouldNotBeNull();

        var page2 = await _client.Crm.V3.Objects.Line_items.GetAsync(config =>
        {
            config.QueryParameters.Limit = 10;
            config.QueryParameters.After = page1.Paging.Next.After;
        });

        page2.ShouldNotBeNull();
        page2.Results.ShouldNotBeNull();
        page2.Results.Count.ShouldBeGreaterThanOrEqualTo(5);
    }

    [Fact]
    public async Task V3_Can_archive_LineItem()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "name", "LineItem To Delete" }
                }
            }
        };

        var created = await _client.Crm.V3.Objects.Line_items.PostAsync(input);
        var LineItemId = created!.Id!;

        await _client.Crm.V3.Objects.Line_items[LineItemId].DeleteAsync();

        var exception = await Should.ThrowAsync<Exception>(async () =>
        {
            await _client.Crm.V3.Objects.Line_items[LineItemId].GetAsync();
        });
    }

    [Fact]
    public async Task V3_Can_list_archived_LineItems()
    {
        var input1 = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "name", "Archived LineItem 1" }
                }
            }
        };
        var input2 = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "name", "Archived LineItem 2" }
                }
            }
        };

        var created1 = await _client.Crm.V3.Objects.Line_items.PostAsync(input1);
        var created2 = await _client.Crm.V3.Objects.Line_items.PostAsync(input2);

        await _client.Crm.V3.Objects.Line_items[created1!.Id!].DeleteAsync();
        await _client.Crm.V3.Objects.Line_items[created2!.Id!].DeleteAsync();

        var archivedList = await _client.Crm.V3.Objects.Line_items.GetAsync(config =>
        {
            config.QueryParameters.Archived = true;
            config.QueryParameters.Properties = ["name"];
        });

        archivedList.ShouldNotBeNull();
        archivedList.Results.ShouldNotBeNull();
        archivedList.Results.Count.ShouldBeGreaterThanOrEqualTo(2);
        archivedList.Results.Any(c => c.Properties?.AdditionalData["name"] as string == "Archived LineItem 1").ShouldBeTrue();
        archivedList.Results.Any(c => c.Properties?.AdditionalData["name"] as string == "Archived LineItem 2").ShouldBeTrue();
    }

    public ValueTask DisposeAsync() => _server.DisposeAsync();
}
