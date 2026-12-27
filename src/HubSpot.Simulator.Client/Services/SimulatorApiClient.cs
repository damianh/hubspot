using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DamianH.HubSpot.Simulator.Client.Models;

namespace DamianH.HubSpot.Simulator.Client.Services;

public sealed class SimulatorApiClient(HttpClient http)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<UiMetadataResponse> GetMetadataAsync() =>
        await http.GetFromJsonAsync<UiMetadataResponse>("/_sim/ui/metadata", JsonOptions)
        ?? new UiMetadataResponse();

    // --- CRM Objects ---
    public async Task<CrmListResponse> SearchObjectsAsync(
        string objectTypeId,
        string? query = null,
        List<SimFilterCondition>? filters = null,
        List<string>? properties = null,
        string? sortProperty = null,
        bool sortDesc = false,
        int limit = 50,
        string? after = null)
    {
        var filterGroups = new List<object>();
        if (filters is { Count: > 0 })
        {
            var valid = filters.Where(f => !string.IsNullOrWhiteSpace(f.PropertyName)).ToList();
            if (valid.Count > 0)
            {
                filterGroups.Add(new
                {
                    filters = valid.Select(f => new
                    {
                        propertyName = f.PropertyName,
                        @operator = f.Operator,
                        value = string.IsNullOrEmpty(f.Value) ? null : f.Value,
                        values = f.Values is { Count: > 0 } ? f.Values : null
                    }).ToList()
                });
            }
        }

        var sorts = new List<object>();
        if (!string.IsNullOrWhiteSpace(sortProperty))
        {
            sorts.Add(new { propertyName = sortProperty, direction = sortDesc ? "DESCENDING" : "ASCENDING" });
        }

        var body = new
        {
            query = string.IsNullOrWhiteSpace(query) ? null : query,
            filterGroups,
            sorts,
            properties = properties ?? [],
            limit,
            after
        };

        try
        {
            var resp = await http.PostAsJsonAsync($"/crm/v3/objects/{Uri.EscapeDataString(objectTypeId)}/search", body);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await ExtractErrorAsync(resp);
                return new CrmListResponse
                {
                    StatusCode = (int)resp.StatusCode,
                    Error = $"HTTP {(int)resp.StatusCode}: {err}"
                };
            }

            return await resp.Content.ReadFromJsonAsync<CrmListResponse>(JsonOptions) ?? new CrmListResponse();
        }
        catch (HttpRequestException ex)
        {
            return new CrmListResponse
            {
                Error = ex.Message
            };
        }
    }

    public async Task<CrmRecordDto?> GetObjectAsync(string objectTypeId, string recordId, IEnumerable<string>? properties = null, bool withHistory = false)
    {
        var result = await GetObjectResultAsync(objectTypeId, recordId, properties, withHistory);
        return result.Record;
    }

    public async Task<CrmRecordResponse> GetObjectResultAsync(string objectTypeId, string recordId, IEnumerable<string>? properties = null, bool withHistory = false)
    {
        var qs = new List<string>();
        var props = properties?.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList() ?? [];
        if (props.Count > 0)
        {
            qs.Add("properties=" + Uri.EscapeDataString(string.Join(",", props)));
            if (withHistory)
            {
                qs.Add("propertiesWithHistory=" + Uri.EscapeDataString(string.Join(",", props)));
            }
        }

        var url = $"/crm/v3/objects/{Uri.EscapeDataString(objectTypeId)}/{Uri.EscapeDataString(recordId)}";
        if (qs.Count > 0) url += "?" + string.Join("&", qs);

        try
        {
            var resp = await http.GetAsync(url);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await ExtractErrorAsync(resp);
                return new CrmRecordResponse
                {
                    StatusCode = (int)resp.StatusCode,
                    Error = $"HTTP {(int)resp.StatusCode}: {err}"
                };
            }

            var record = await resp.Content.ReadFromJsonAsync<CrmRecordDto>(JsonOptions);
            return new CrmRecordResponse
            {
                Record = record,
                StatusCode = (int)resp.StatusCode
            };
        }
        catch (HttpRequestException ex)
        {
            return new CrmRecordResponse
            {
                Error = ex.Message
            };
        }
    }

    public async Task<Dictionary<string, CrmRecordDto>> BatchReadObjectsAsync(
        string objectTypeId,
        IEnumerable<string> recordIds,
        IEnumerable<string>? properties = null,
        bool withHistory = false)
    {
        const int batchSize = 100;
        var uniqueIds = recordIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var records = new Dictionary<string, CrmRecordDto>(StringComparer.Ordinal);
        if (uniqueIds.Count == 0)
        {
            return records;
        }

        var props = properties?.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList() ?? [];
        var url = $"/crm/v3/objects/{Uri.EscapeDataString(objectTypeId)}/batch/read";

        foreach (var chunk in uniqueIds.Chunk(batchSize))
        {
            var body = new
            {
                inputs = chunk.Select(id => new { id }).ToArray(),
                properties = props.Count > 0 ? props : null,
                propertiesWithHistory = withHistory && props.Count > 0 ? props : null
            };

            var resp = await http.PostAsJsonAsync(url, body);
            if (!resp.IsSuccessStatusCode)
            {
                continue;
            }

            var batch = await resp.Content.ReadFromJsonAsync<CrmListResponse>(JsonOptions);
            if (batch?.Results is null)
            {
                continue;
            }

            foreach (var item in batch.Results)
            {
                if (!string.IsNullOrEmpty(item.Id))
                {
                    records[item.Id] = item;
                }
            }
        }

        return records;
    }

    public async Task<(bool Ok, CrmRecordDto? Record, string? Error)> CreateObjectAsync(
        string objectTypeId,
        Dictionary<string, string?> properties,
        List<object>? associations = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/crm/v3/objects/{Uri.EscapeDataString(objectTypeId)}");
        req.Headers.Add("X-HubSpot-Sim-Source", "CRM_UI");
        object payload = associations is { Count: > 0 }
            ? new { properties, associations }
            : new { properties };
        req.Content = JsonContent.Create(payload);

        var resp = await http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            return (false, null, await ExtractErrorAsync(resp));
        }

        var rec = await resp.Content.ReadFromJsonAsync<CrmRecordDto>(JsonOptions);
        return (true, rec, null);
    }

    public async Task<(bool Ok, CrmRecordDto? Record, string? Error)> UpdateObjectAsync(
        string objectTypeId,
        string recordId,
        Dictionary<string, string?> properties)
    {
        using var req = new HttpRequestMessage(HttpMethod.Patch, $"/crm/v3/objects/{Uri.EscapeDataString(objectTypeId)}/{Uri.EscapeDataString(recordId)}");
        req.Headers.Add("X-HubSpot-Sim-Source", "CRM_UI");
        req.Content = JsonContent.Create(new { properties });

        var resp = await http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            return (false, null, await ExtractErrorAsync(resp));
        }

        var rec = await resp.Content.ReadFromJsonAsync<CrmRecordDto>(JsonOptions);
        return (true, rec, null);
    }

    public async Task<bool> DeleteObjectAsync(string objectTypeId, string recordId)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, $"/crm/v3/objects/{Uri.EscapeDataString(objectTypeId)}/{Uri.EscapeDataString(recordId)}");
        req.Headers.Add("X-HubSpot-Sim-Source", "CRM_UI");
        var resp = await http.SendAsync(req);
        return resp.IsSuccessStatusCode;
    }

    public async Task<(bool Ok, string? Error)> MergeObjectsAsync(string objectTypeId, string primaryObjectId, string objectIdToMerge)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/crm/v3/objects/{Uri.EscapeDataString(objectTypeId)}/merge");
        req.Headers.Add("X-HubSpot-Sim-Source", "CRM_UI");
        req.Content = JsonContent.Create(new { primaryObjectId, objectIdToMerge });
        var resp = await http.SendAsync(req);
        return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtractErrorAsync(resp));
    }

    // --- Associations v4 ---
    public async Task<List<AssociationV4ResultDto>> GetAssociationsAsync(string fromObjectTypeId, string fromObjectId, string toObjectTypeId)
    {
        var resp = await http.GetAsync($"/crm/v4/objects/{Uri.EscapeDataString(fromObjectTypeId)}/{Uri.EscapeDataString(fromObjectId)}/associations/{Uri.EscapeDataString(toObjectTypeId)}");
        if (!resp.IsSuccessStatusCode) return [];
        var doc = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        if (doc.TryGetProperty("results", out var resultsEl) && resultsEl.ValueKind == JsonValueKind.Array)
        {
            return resultsEl.Deserialize<List<AssociationV4ResultDto>>(JsonOptions) ?? [];
        }
        return [];
    }

    public async Task<bool> CreateDefaultAssociationAsync(string fromObjectTypeId, string fromObjectId, string toObjectTypeId, string toObjectId)
    {
        using var req = new HttpRequestMessage(
            HttpMethod.Put,
            $"/crm/v4/objects/{Uri.EscapeDataString(fromObjectTypeId)}/{Uri.EscapeDataString(fromObjectId)}/associations/default/{Uri.EscapeDataString(toObjectTypeId)}/{Uri.EscapeDataString(toObjectId)}");
        req.Headers.Add("X-HubSpot-Sim-Source", "CRM_UI");
        var resp = await http.SendAsync(req);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> DeleteAssociationAsync(string fromObjectTypeId, string fromObjectId, string toObjectTypeId, string toObjectId)
    {
        using var req = new HttpRequestMessage(
            HttpMethod.Delete,
            $"/crm/v4/objects/{Uri.EscapeDataString(fromObjectTypeId)}/{Uri.EscapeDataString(fromObjectId)}/associations/{Uri.EscapeDataString(toObjectTypeId)}/{Uri.EscapeDataString(toObjectId)}");
        req.Headers.Add("X-HubSpot-Sim-Source", "CRM_UI");
        var resp = await http.SendAsync(req);
        return resp.IsSuccessStatusCode;
    }

    // --- Lists ---
    public async Task<List<ListSummaryDto>> SearchListsAsync(string? query = null)
    {
        var resp = await http.GetAsync("/crm/v3/lists/");
        if (!resp.IsSuccessStatusCode) return [];
        var doc = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var result = new List<ListSummaryDto>();
        if (doc.TryGetProperty("lists", out var listsEl) && listsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in listsEl.EnumerateArray())
            {
                var dto = new ListSummaryDto
                {
                    ListId = item.TryGetProperty("listId", out var lid) ? lid.ToString() : string.Empty,
                    Name = item.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty,
                    ObjectTypeId = item.TryGetProperty("objectTypeId", out var ot) ? ot.GetString() ?? "0-1" : "0-1",
                    ProcessingType = item.TryGetProperty("processingType", out var pt) ? pt.GetString() ?? "MANUAL" : "MANUAL",
                    Size = item.TryGetProperty("size", out var sz) && sz.TryGetInt32(out var s) ? s : 0
                };
                if (string.IsNullOrWhiteSpace(query) || dto.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(dto);
                }
            }
        }
        return result;
    }

    public async Task<List<string>> GetListMembershipsAsync(string listId)
    {
        var resp = await http.GetAsync($"/crm/v3/lists/{Uri.EscapeDataString(listId)}/memberships?limit=200");
        if (!resp.IsSuccessStatusCode) return [];
        var doc = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var ids = new List<string>();
        if (doc.TryGetProperty("results", out var res) && res.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in res.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) ids.Add(item.GetString()!);
                else if (item.TryGetProperty("recordId", out var rid)) ids.Add(rid.ToString());
            }
        }
        return ids;
    }

    public async Task<(bool Ok, string? Error)> CreateListAsync(string name, string objectTypeId, string processingType, string? filterProp, string? filterOp, string? filterVal)
    {
        object payload;
        if (processingType == "DYNAMIC" && !string.IsNullOrWhiteSpace(filterProp))
        {
            payload = new
            {
                name,
                objectTypeId,
                processingType = "DYNAMIC",
                filterBranch = new
                {
                    filterBranchType = "OR",
                    filterBranches = new[]
                    {
                        new
                        {
                            filterBranchType = "AND",
                            filters = new[]
                            {
                                new
                                {
                                    filterType = "PROPERTY",
                                    property = filterProp,
                                    operation = new { @operator = filterOp ?? "EQ", value = filterVal ?? string.Empty }
                                }
                            }
                        }
                    }
                }
            };
        }
        else
        {
            payload = new { name, objectTypeId, processingType = "MANUAL" };
        }

        var resp = await http.PostAsJsonAsync("/crm/v3/lists", payload);
        return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtractErrorAsync(resp));
    }

    public async Task<bool> AddListMembersAsync(string listId, List<string> recordIds)
    {
        var resp = await http.PutAsJsonAsync($"/crm/v3/lists/{Uri.EscapeDataString(listId)}/memberships/add", new { recordIds });
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> RemoveListMembersAsync(string listId, List<string> recordIds)
    {
        var resp = await http.PutAsJsonAsync($"/crm/v3/lists/{Uri.EscapeDataString(listId)}/memberships/remove", new { recordIds });
        return resp.IsSuccessStatusCode;
    }

    // --- Properties & Custom Schemas ---
    public async Task<(bool Ok, string? Error)> CreatePropertyAsync(string objectTypeId, object request)
    {
        var resp = await http.PostAsJsonAsync($"/crm/v3/properties/{Uri.EscapeDataString(objectTypeId)}", request);
        return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtractErrorAsync(resp));
    }

    public async Task<(bool Ok, string? Error)> CreateCustomSchemaAsync(object request)
    {
        var resp = await http.PostAsJsonAsync("/crm/v3/schemas", request);
        return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtractErrorAsync(resp));
    }

    // --- Control Plane /_sim/* ---
    public async Task<List<DomainEventDto>> GetEventsAsync(int limit = 150)
    {
        var doc = await http.GetFromJsonAsync<JsonElement>($"/_sim/events?limit={limit}", JsonOptions);
        return doc.TryGetProperty("results", out var r)
            ? r.Deserialize<List<DomainEventDto>>(JsonOptions) ?? []
            : [];
    }

    public async Task<List<WebhookDeliveryDto>> GetWebhookDeliveriesAsync(int limit = 100)
    {
        var doc = await http.GetFromJsonAsync<JsonElement>($"/_sim/webhooks/deliveries?limit={limit}", JsonOptions);
        return doc.TryGetProperty("results", out var r)
            ? r.Deserialize<List<WebhookDeliveryDto>>(JsonOptions) ?? []
            : [];
    }

    public async Task<bool> ReplayWebhookAsync(string deliveryId)
    {
        var resp = await http.PostAsync($"/_sim/webhooks/deliveries/{Uri.EscapeDataString(deliveryId)}/replay", null);
        return resp.IsSuccessStatusCode;
    }

    public async Task<List<OutboxEmailDto>> GetOutboxEmailsAsync()
    {
        var doc = await http.GetFromJsonAsync<JsonElement>("/_sim/outbox/emails?limit=100", JsonOptions);
        return doc.TryGetProperty("results", out var r) ? r.Deserialize<List<OutboxEmailDto>>(JsonOptions) ?? [] : [];
    }

    public async Task<List<OutboxTimelineDto>> GetOutboxTimelineAsync()
    {
        var doc = await http.GetFromJsonAsync<JsonElement>("/_sim/outbox/timeline?limit=100", JsonOptions);
        return doc.TryGetProperty("results", out var r) ? r.Deserialize<List<OutboxTimelineDto>>(JsonOptions) ?? [] : [];
    }

    public async Task<List<WorkflowDto>> GetWorkflowsAsync()
    {
        var doc = await http.GetFromJsonAsync<JsonElement>("/_sim/workflows", JsonOptions);
        return doc.TryGetProperty("results", out var r) ? r.Deserialize<List<WorkflowDto>>(JsonOptions) ?? [] : [];
    }

    public async Task<List<WorkflowExecutionDto>> GetWorkflowExecutionsAsync()
    {
        var doc = await http.GetFromJsonAsync<JsonElement>("/_sim/workflows/executions?limit=100", JsonOptions);
        return doc.TryGetProperty("results", out var r) ? r.Deserialize<List<WorkflowExecutionDto>>(JsonOptions) ?? [] : [];
    }

    public async Task<bool> CreateWorkflowAsync(WorkflowDto wf)
    {
        var resp = await http.PostAsJsonAsync("/_sim/workflows", wf);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> UpdateWorkflowAsync(string id, WorkflowDto wf)
    {
        var resp = await http.PutAsJsonAsync($"/_sim/workflows/{Uri.EscapeDataString(id)}", wf);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> DeleteWorkflowAsync(string id)
    {
        var resp = await http.DeleteAsync($"/_sim/workflows/{Uri.EscapeDataString(id)}");
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> EnrollWorkflowAsync(string id, string recordId)
    {
        var resp = await http.PostAsync($"/_sim/workflows/{Uri.EscapeDataString(id)}/enroll/{Uri.EscapeDataString(recordId)}", null);
        return resp.IsSuccessStatusCode;
    }

    public async Task<ClockState> FreezeClockAsync()
    {
        var resp = await http.PostAsJsonAsync("/_sim/clock/freeze", new { });
        return await resp.Content.ReadFromJsonAsync<ClockState>(JsonOptions) ?? new ClockState();
    }

    public async Task<ClockState> ResumeClockAsync()
    {
        var resp = await http.PostAsync("/_sim/clock/resume", null);
        return await resp.Content.ReadFromJsonAsync<ClockState>(JsonOptions) ?? new ClockState();
    }

    public async Task<ClockState> AdvanceClockAsync(int seconds = 0, int minutes = 0, int hours = 0, int days = 0)
    {
        var resp = await http.PostAsJsonAsync("/_sim/clock/advance", new { seconds, minutes, hours, days });
        return await resp.Content.ReadFromJsonAsync<ClockState>(JsonOptions) ?? new ClockState();
    }

    public async Task<string> ExportSnapshotJsonAsync() => await http.GetStringAsync("/_sim/snapshot");

    public async Task<(bool Ok, string? Error)> ImportSnapshotJsonAsync(string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        var resp = await http.PostAsync("/_sim/snapshot", content);
        return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtractErrorAsync(resp));
    }

    public async Task<bool> ResetPortalAsync(string? seed = null)
    {
        var url = string.IsNullOrWhiteSpace(seed) ? "/_sim/reset" : $"/_sim/reset?seed={Uri.EscapeDataString(seed)}";
        var resp = await http.PostAsync(url, null);
        return resp.IsSuccessStatusCode;
    }

    public async Task<RateLimitConfigDto> UpdateRateLimitAsync(bool enabled, int burstLimit, int burstWindowMs, int dailyLimit)
    {
        var resp = await http.PutAsJsonAsync("/_sim/policies/ratelimit", new { enabled, burstLimit, burstWindowMs, dailyLimit });
        return await resp.Content.ReadFromJsonAsync<RateLimitConfigDto>(JsonOptions) ?? new RateLimitConfigDto();
    }

    public async Task<RateLimitConfigDto> ResetRateLimitBucketsAsync()
    {
        var resp = await http.PostAsync("/_sim/policies/ratelimit/reset", null);
        return await resp.Content.ReadFromJsonAsync<RateLimitConfigDto>(JsonOptions) ?? new RateLimitConfigDto();
    }

    public async Task<bool> AddFaultRuleAsync(FaultRuleDto rule)
    {
        var resp = await http.PostAsJsonAsync("/_sim/policies/faults", rule);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> DeleteFaultRuleAsync(string id)
    {
        var resp = await http.DeleteAsync($"/_sim/policies/faults/{Uri.EscapeDataString(id)}");
        return resp.IsSuccessStatusCode;
    }

    public async Task<List<ExtensionLogDto>> GetExtensionLogsAsync(int limit = 100)
    {
        var doc = await http.GetFromJsonAsync<JsonElement>($"/_sim/extensions/logs?limit={limit}", JsonOptions);
        return doc.TryGetProperty("results", out var r) ? r.Deserialize<List<ExtensionLogDto>>(JsonOptions) ?? [] : [];
    }

    public Task ClearExtensionLogsAsync() => http.DeleteAsync("/_sim/extensions/logs");

    public async Task<List<LegacyCardResultDto>> GetLegacyCardsAsync(string objectTypeId, string objectId)
    {
        var doc = await http.GetFromJsonAsync<JsonElement>(
            $"/_sim/extensions/legacy-cards?objectTypeId={Uri.EscapeDataString(objectTypeId)}&objectId={Uri.EscapeDataString(objectId)}",
            JsonOptions);
        return doc.TryGetProperty("results", out var r) ? r.Deserialize<List<LegacyCardResultDto>>(JsonOptions) ?? [] : [];
    }

    private static async Task<string> ExtractErrorAsync(HttpResponseMessage resp)
    {
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            var doc = JsonSerializer.Deserialize<JsonElement>(body);
            if (doc.TryGetProperty("message", out var msg)) return msg.GetString() ?? body;
        }
        catch
        {
            // Return raw body fallback
        }
        return string.IsNullOrWhiteSpace(body) ? $"HTTP {(int)resp.StatusCode}" : body;
    }
}
