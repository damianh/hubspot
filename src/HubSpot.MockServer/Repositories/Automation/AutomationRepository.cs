namespace DamianH.HubSpot.MockServer.Repositories.Automation;

internal class AutomationRepository
{
    private readonly Lock _lock = new();
    private readonly Dictionary<int, List<CustomAction>> _actionsByApp = new();
    private readonly Dictionary<string, CallbackCompletion> _callbacks = new();

    public IReadOnlyList<CustomAction> GetActionsForApp(int appId)
    {
        lock (_lock)
        {
            return _actionsByApp.TryGetValue(appId, out var actions)
                ? actions.ToList()
                : [];
        }
    }

    public void AddAction(CustomAction action)
    {
        lock (_lock)
        {
            if (!_actionsByApp.TryGetValue(action.AppId, out var list))
            {
                list = [];
                _actionsByApp[action.AppId] = list;
            }
            list.Add(action);
        }
    }

    public void CompleteCallback(CallbackCompletion completion)
    {
        lock (_lock)
        {
            _callbacks[completion.CallbackId] = completion;
        }
    }

    public CallbackCompletion? GetCallback(string callbackId)
    {
        lock (_lock)
        {
            _callbacks.TryGetValue(callbackId, out var completion);
            return completion;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _actionsByApp.Clear();
            _callbacks.Clear();
        }
    }
}
