using System.Text.Json;
using DamianH.HubSpot.Simulator.Client.Models;
using Microsoft.JSInterop;

namespace DamianH.HubSpot.Simulator.Client.Services;

public sealed class SimulatorState(SimulatorApiClient api, IJSRuntime js) : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private DotNetObjectReference<SimulatorState>? _dotNetRef;
    private Task? _initTask;

    public UiMetadataResponse Metadata { get; private set; } = new();
    public List<DomainEventDto> LiveEvents { get; } = [];
    public List<ToastMessage> Toasts { get; } = [];

    public bool DevToolsOpen { get; set; }
    public string DevToolsTab { get; set; } = "events";
    public int UnreadEventCount { get; private set; }

    public string? PreviewObjectTypeId { get; private set; }
    public string? PreviewRecordId { get; private set; }
    public IframeModalState? ActiveIframeModal { get; private set; }

    public event Action? OnChanged;
    public event Action<DomainEventDto>? OnDomainEvent;
    public event Action<string?>? OnPortalDataChanged;

    public Task EnsureInitializedAsync()
    {
        _initTask ??= InitializeCoreAsync();
        return _initTask;
    }

    private async Task InitializeCoreAsync()
    {
        await RefreshMetadataAsync();
        var recent = await api.GetEventsAsync(100);
        LiveEvents.Clear();
        LiveEvents.AddRange(recent);

        _dotNetRef = DotNetObjectReference.Create(this);
        await js.InvokeVoidAsync("hubSpotSim.startEventStream", _dotNetRef);
        NotifyChanged();
    }

    public async Task RefreshMetadataAsync()
    {
        Metadata = await api.GetMetadataAsync();
        NotifyChanged();
    }

    public ObjectTypeMeta? GetObjectType(string objectTypeIdOrName) =>
        Metadata.ObjectTypes.FirstOrDefault(o =>
            string.Equals(o.ObjectTypeId, objectTypeIdOrName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(o.Name, objectTypeIdOrName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(o.RouteSegment, objectTypeIdOrName, StringComparison.OrdinalIgnoreCase));

    public string GetRecordDisplayName(ObjectTypeMeta? meta, CrmRecordDto record)
    {
        if (meta is not null && !string.IsNullOrWhiteSpace(meta.PrimaryDisplayProperty))
        {
            if (meta.ObjectTypeId == "0-1")
            {
                var fn = record.Properties.GetValueOrDefault("firstname");
                var ln = record.Properties.GetValueOrDefault("lastname");
                var full = $"{fn} {ln}".Trim();
                if (!string.IsNullOrEmpty(full)) return full;
                var email = record.Properties.GetValueOrDefault("email");
                if (!string.IsNullOrEmpty(email)) return email;
            }

            var val = record.Properties.GetValueOrDefault(meta.PrimaryDisplayProperty);
            if (!string.IsNullOrWhiteSpace(val)) return val;
        }

        return record.Properties.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
            ?? $"{meta?.SingularLabel ?? "Record"} #{record.Id}";
    }

    public void OpenPreview(string objectTypeId, string recordId)
    {
        PreviewObjectTypeId = objectTypeId;
        PreviewRecordId = recordId;
        NotifyChanged();
    }

    public void ClosePreview()
    {
        PreviewObjectTypeId = null;
        PreviewRecordId = null;
        NotifyChanged();
    }

    public void OpenIframeModal(IframeModalState modal)
    {
        ActiveIframeModal = modal;
        NotifyChanged();
    }

    public void CloseIframeModal()
    {
        ActiveIframeModal = null;
        NotifyChanged();
    }

    public List<UiExtensionMeta> GetExtensionsForSlot(string location, string? objectTypeId = null) =>
        Metadata.Extensions
            .Where(e => string.Equals(e.Location, location, StringComparison.OrdinalIgnoreCase))
            .Where(e => string.IsNullOrWhiteSpace(objectTypeId) ||
                        e.ObjectTypes.Count == 0 ||
                        e.ObjectTypes.Any(o => o == "*" || string.Equals(o, objectTypeId, StringComparison.OrdinalIgnoreCase)))
            .ToList();

    public void ToggleDevTools(string? tab = null)
    {
        if (!string.IsNullOrWhiteSpace(tab))
        {
            DevToolsTab = tab;
            DevToolsOpen = true;
        }
        else
        {
            DevToolsOpen = !DevToolsOpen;
        }

        if (DevToolsOpen) UnreadEventCount = 0;
        NotifyChanged();
    }

    public void ShowToast(string message, string type = "info", string? title = null)
    {
        var toast = new ToastMessage { Title = title, Message = message, Type = type };
        Toasts.Insert(0, toast);
        if (Toasts.Count > 5) Toasts.RemoveAt(Toasts.Count - 1);
        NotifyChanged();

        _ = DismissAfterAsync(toast.Id);
    }

    public void DismissToast(Guid id)
    {
        Toasts.RemoveAll(t => t.Id == id);
        NotifyChanged();
    }

    private async Task DismissAfterAsync(Guid id)
    {
        await Task.Delay(4500);
        if (Toasts.RemoveAll(t => t.Id == id) > 0)
        {
            NotifyChanged();
        }
    }

    [JSInvokable]
    public async Task OnSseDomainEvent(string json)
    {
        try
        {
            var evt = JsonSerializer.Deserialize<DomainEventDto>(json, JsonOptions);
            if (evt is null) return;

            LiveEvents.Insert(0, evt);
            if (LiveEvents.Count > 300) LiveEvents.RemoveAt(LiveEvents.Count - 1);
            if (!DevToolsOpen) UnreadEventCount++;

            OnDomainEvent?.Invoke(evt);
            NotifyChanged();

            if (evt.EventType is "record.created" or "record.deleted" or "record.merged")
            {
                await RefreshMetadataAsync();
            }
        }
        catch
        {
            // Ignore malformed SSE payload
        }
    }

    public void NotifyChanged() => OnChanged?.Invoke();

    public void NotifyPortalDataChanged(string? objectTypeId = null) => OnPortalDataChanged?.Invoke(objectTypeId);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await js.InvokeVoidAsync("hubSpotSim.stopEventStream");
        }
        catch
        {
            // Ignore JS interop disposal errors
        }

        _dotNetRef?.Dispose();
    }
}
