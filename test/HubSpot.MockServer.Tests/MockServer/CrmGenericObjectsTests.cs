using DamianH.HubSpot.KiotaClient.V3.CRM.CustomObjects;
using DamianH.HubSpot.KiotaClient.V3.CRM.CustomObjects.Models;
using DamianH.HubSpot.KiotaClient.V3.CRM.Models;
using DamianH.HubSpot.MockServer.Registry;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;

namespace DamianH.HubSpot.MockServer;

public class CrmGenericObjectsTests : IAsyncLifetime
{
    private HubSpotMockServer _server = null!;
    private HubSpotCRMCustomObjectsClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _server = await HubSpotMockServer.StartNew();
        var requestAdapter = new HttpClientRequestAdapter(new AnonymousAuthenticationProvider())
        {
            BaseUrl = _server.Uri.ToString()
        };
        _client = new HubSpotCRMCustomObjectsClient(requestAdapter);
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private void RegisterSchema(string name, string primaryProperty, params string[] extraProperties)
    {
        var props = extraProperties.Select(p => new PropertyMetadata
        {
            ObjectTypeId = name,
            Name = p,
            Label = p,
            Type = "string",
            FieldType = "text"
        }).ToList();

        _server.Registry.CreateCustomSchema(name, name, $"{name}s", primaryProperty, initialProperties: props);
    }

    [Fact]
    public async Task Unregistered_custom_object_returns_404_under_strict_validation()
    {
        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object> { { "name", "Ghost" } }
            }
        };

        var ex = await Should.ThrowAsync<ApiException>(async () =>
            await _client.Crm.V3.Objects["unregistered_type"].PostAsync(input));
        ex.ResponseStatusCode.ShouldBe(404);
    }

    [Fact]
    public async Task Can_create_custom_object()
    {
        var customObjectType = "custom_pets";
        RegisterSchema(customObjectType, "name", "species", "age");

        var input = new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "name", "Fluffy" },
                    { "species", "Cat" },
                    { "age", "3" }
                }
            }
        };

        var result = await _client.Crm.V3.Objects[customObjectType].PostAsync(input);

        result.ShouldNotBeNull();
        result.Id.ShouldNotBeNullOrWhiteSpace();
        result.Properties.ShouldNotBeNull();
        result.Properties.AdditionalData["name"].ShouldBe("Fluffy");
        result.Properties.AdditionalData["species"].ShouldBe("Cat");
        result.Properties.AdditionalData["age"].ShouldBe("3");
    }

    [Fact]
    public async Task Can_list_custom_objects()
    {
        var customObjectType = "custom_books";
        RegisterSchema(customObjectType, "title", "author");

        await _client.Crm.V3.Objects[customObjectType].PostAsync(new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "title", "1984" },
                    { "author", "George Orwell" }
                }
            }
        });

        await _client.Crm.V3.Objects[customObjectType].PostAsync(new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object>
                {
                    { "title", "Brave New World" },
                    { "author", "Aldous Huxley" }
                }
            }
        });

        var result = await _client.Crm.V3.Objects[customObjectType].GetAsync();

        result.ShouldNotBeNull();
        result.Results.ShouldNotBeNull();
        result.Results.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Different_custom_object_types_are_isolated()
    {
        var type1 = "custom_apples";
        var type2 = "custom_oranges";
        RegisterSchema(type1, "variety");
        RegisterSchema(type2, "variety");

        await _client.Crm.V3.Objects[type1].PostAsync(new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object> { { "variety", "Granny Smith" } }
            }
        });

        await _client.Crm.V3.Objects[type2].PostAsync(new SimplePublicObjectInputForCreate
        {
            Properties = new SimplePublicObjectInputForCreate_properties
            {
                AdditionalData = new Dictionary<string, object> { { "variety", "Navel" } }
            }
        });

        var apples = await _client.Crm.V3.Objects[type1].GetAsync();
        var oranges = await _client.Crm.V3.Objects[type2].GetAsync();

        apples.ShouldNotBeNull();
        apples.Results.ShouldNotBeNull();
        apples.Results.Count.ShouldBe(1);
        oranges.ShouldNotBeNull();
        oranges.Results.ShouldNotBeNull();
        oranges.Results.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Can_search_custom_objects_with_in_filter_values()
    {
        var customObjectType = "custom_licenses";
        RegisterSchema(customObjectType, "license_id");

        foreach (var licenseId in new[] { "license-1", "license-2", "license-3" })
        {
            await _client.Crm.V3.Objects[customObjectType].PostAsync(new SimplePublicObjectInputForCreate
            {
                Properties = new SimplePublicObjectInputForCreate_properties
                {
                    AdditionalData = new Dictionary<string, object> { { "license_id", licenseId } }
                }
            });
        }

        var result = await _client.Crm.V3.Objects[customObjectType].Search.PostAsync(new PublicObjectSearchRequest
        {
            FilterGroups =
            [
                new FilterGroup
                {
                    Filters =
                    [
                        new Filter
                        {
                            PropertyName = "license_id",
                            Operator = Filter_operator.IN,
                            Values = ["license-1", "license-3"]
                        }
                    ]
                }
            ]
        });

        result.ShouldNotBeNull();
        result.Results.ShouldNotBeNull();
        result.Results.Count.ShouldBe(2);
        result.Results.Select(item => item.Properties?.AdditionalData["license_id"] as string)
            .ShouldBe(["license-1", "license-3"], ignoreOrder: true);
    }
}
