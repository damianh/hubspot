using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DamianH.HubSpot.MockServer.Commands;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Events;
using DamianH.HubSpot.MockServer.Query;
using DamianH.HubSpot.MockServer.Registry;
using DamianH.HubSpot.MockServer.Repositories.List;
using DamianH.HubSpot.MockServer.Storage;

namespace DamianH.HubSpot.MockServer.Engines;

public sealed class WorkflowTrigger
{
    public List<string> EventTypes { get; set; } = ["record.created", "record.propertyChanged"];
    public List<QueryFilterGroup> FilterGroups { get; set; } = [];
}

public sealed class WorkflowAction
{
    public required string Type { get; set; } // SET_PROPERTY, CLEAR_PROPERTY, INCREMENT_PROPERTY, CREATE_RECORD, CREATE_TASK, ADD_TO_LIST, REMOVE_FROM_LIST, SEND_WEBHOOK, SEND_EMAIL, DELAY, BRANCH
    public string? PropertyName { get; set; }
    public string? Value { get; set; }
    public decimal? Amount { get; set; }
    public string? TargetObjectType { get; set; }
    public Dictionary<string, string?>? Properties { get; set; }
    public bool AssociateWithEnrolled { get; set; } = true;
    public string? ListId { get; set; }
    public string? WebhookUrl { get; set; }
    public string? EmailId { get; set; }
    public string? Subject { get; set; }
    public string? ToProperty { get; set; }
    public int DelaySeconds { get; set; }
    public List<QueryFilterGroup>? BranchFilterGroups { get; set; }
    public List<WorkflowAction>? ThenActions { get; set; }
    public List<WorkflowAction>? ElseActions { get; set; }
}

public sealed class WorkflowDefinition
{
    public string Id { get; set; } = string.Empty;
    public required string Name { get; set; }
    public required string ObjectTypeId { get; set; }
    public bool Enabled { get; set; } = true;
    public bool AllowReEnrollment { get; set; }
    public WorkflowTrigger Trigger { get; set; } = new();
    public List<WorkflowAction> Actions { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class WorkflowContinuationFrame
{
    public List<WorkflowAction> Actions { get; set; } = [];
    public int NextIndex { get; set; }
}

public sealed class WorkflowExecutionLogEntry
{
    public required string ExecutionId { get; set; }
    public required string WorkflowId { get; set; }
    public required string WorkflowName { get; set; }
    public required string ObjectTypeId { get; set; }
    public required string RecordId { get; set; }
    public string Status { get; set; } = "Completed"; // Completed, WaitingDelay, Failed
    public int CurrentStepIndex { get; set; }
    public List<WorkflowContinuationFrame> PendingFrames { get; set; } = [];
    public DateTimeOffset? ResumeAt { get; set; }
    public List<string> StepsExecuted { get; set; } = [];
    public string? Error { get; set; }
    public string? CorrelationId { get; set; }
    public int Depth { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed partial class WorkflowEngine : IDomainEventSubscriber, ISnapshotParticipant, IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, WorkflowDefinition> _workflows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _enrolledRecords = new(StringComparer.Ordinal);
    private readonly List<WorkflowExecutionLogEntry> _executions = [];
    private long _nextWorkflowId = 1;
    private Timer? _delayTimer;
    private bool _disposed;

    private readonly PortalConcurrencyGate _gate;
    private readonly ObjectTypeRegistry _registry;
    private readonly CrmRecordStore _records;
    private readonly AssociationGraph _associations;
    private readonly FilterCompiler _filterCompiler;
    private readonly CommandBus _commandBus;
    private readonly DomainEventBus _eventBus;
    private readonly SimulatorOutbox _outbox;
    private readonly ListRepository _listRepository;
    private readonly SimulatorClock _clock;
    private readonly IHttpClientFactory _httpClientFactory;

    internal WorkflowEngine(
        PortalConcurrencyGate gate,
        ObjectTypeRegistry registry,
        CrmRecordStore records,
        AssociationGraph associations,
        FilterCompiler filterCompiler,
        CommandBus commandBus,
        DomainEventBus eventBus,
        SimulatorOutbox outbox,
        ListRepository listRepository,
        SimulatorClock clock,
        IHttpClientFactory httpClientFactory)
    {
        _gate = gate;
        _registry = registry;
        _records = records;
        _associations = associations;
        _filterCompiler = filterCompiler;
        _commandBus = commandBus;
        _eventBus = eventBus;
        _outbox = outbox;
        _listRepository = listRepository;
        _clock = clock;
        _httpClientFactory = httpClientFactory;

        _clock.ClockAdvanced += OnClockAdvanced;
        _clock.ClockUnfrozen += OnClockUnfrozen;
    }

    public int Order => 30;
    public string SnapshotKey => "workflows";

    public WorkflowDefinition CreateWorkflow(WorkflowDefinition workflow)
    {
        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            var objectTypeId = _registry.ResolveOrFallback(workflow.ObjectTypeId);
            ValidateWorkflowFilters(objectTypeId, workflow);

            workflow.Id = string.IsNullOrWhiteSpace(workflow.Id)
                ? (_nextWorkflowId++).ToString(CultureInfo.InvariantCulture)
                : workflow.Id;
            if (long.TryParse(workflow.Id, CultureInfo.InvariantCulture, out var numericId) && numericId >= _nextWorkflowId)
            {
                _nextWorkflowId = numericId + 1;
            }

            workflow.ObjectTypeId = objectTypeId;
            workflow.CreatedAt = now;
            workflow.UpdatedAt = now;
            _workflows[workflow.Id] = workflow;
            _enrolledRecords.TryAdd(workflow.Id, new HashSet<string>(StringComparer.Ordinal));
            return workflow;
        }
    }

    public WorkflowDefinition? UpdateWorkflow(string id, Action<WorkflowDefinition> mutate)
    {
        lock (_lock)
        {
            if (!_workflows.TryGetValue(id, out var wf)) return null;
            var candidate = new WorkflowDefinition
            {
                Id = wf.Id,
                Name = wf.Name,
                ObjectTypeId = wf.ObjectTypeId,
                Enabled = wf.Enabled,
                AllowReEnrollment = wf.AllowReEnrollment,
                Trigger = wf.Trigger,
                Actions = wf.Actions,
                CreatedAt = wf.CreatedAt,
                UpdatedAt = wf.UpdatedAt
            };
            mutate(candidate);
            candidate.ObjectTypeId = _registry.ResolveOrFallback(candidate.ObjectTypeId);
            ValidateWorkflowFilters(candidate.ObjectTypeId, candidate);
            candidate.UpdatedAt = _clock.GetUtcNow();
            _workflows[id] = candidate;
            return candidate;
        }
    }

    private void ValidateWorkflowFilters(string objectTypeId, WorkflowDefinition wf)
    {
        _ = _filterCompiler.CompilePredicate(objectTypeId, wf.Trigger.FilterGroups);
        ValidateActionFilters(objectTypeId, wf.Actions);
    }

    private void ValidateActionFilters(string objectTypeId, IReadOnlyList<WorkflowAction>? actions)
    {
        if (actions is null) return;
        foreach (var action in actions)
        {
            if (action.BranchFilterGroups is not null)
            {
                _ = _filterCompiler.CompilePredicate(objectTypeId, action.BranchFilterGroups);
            }

            ValidateActionFilters(objectTypeId, action.ThenActions);
            ValidateActionFilters(objectTypeId, action.ElseActions);
        }
    }

    public bool DeleteWorkflow(string id)
    {
        lock (_lock)
        {
            _enrolledRecords.Remove(id);
            var removed = _workflows.Remove(id);
            if (removed)
            {
                var now = _clock.GetUtcNow();
                foreach (var exec in _executions)
                {
                    if (string.Equals(exec.WorkflowId, id, StringComparison.Ordinal) &&
                        string.Equals(exec.Status, "WaitingDelay", StringComparison.Ordinal))
                    {
                        exec.Status = "Cancelled";
                        exec.ResumeAt = null;
                        exec.PendingFrames.Clear();
                        exec.CompletedAt = now;
                    }
                }

                ScheduleNextDelayLocked();
            }

            return removed;
        }
    }

    public WorkflowDefinition? GetWorkflow(string id)
    {
        lock (_lock) return _workflows.GetValueOrDefault(id);
    }

    public IReadOnlyList<WorkflowDefinition> GetAllWorkflows()
    {
        lock (_lock) return _workflows.Values.OrderBy(w => w.Id, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<WorkflowExecutionLogEntry> GetExecutions(string? workflowId = null, int limit = 100)
    {
        lock (_lock)
        {
            IEnumerable<WorkflowExecutionLogEntry> query = _executions;
            if (!string.IsNullOrWhiteSpace(workflowId))
            {
                query = query.Where(e => string.Equals(e.WorkflowId, workflowId, StringComparison.Ordinal));
            }
            return query.OrderByDescending(e => e.StartedAt).Take(limit).ToList();
        }
    }

    public void OnEvent(DomainEvent domainEvent, EventDispatchContext context)
    {
        if (string.IsNullOrEmpty(domainEvent.ObjectTypeId) || string.IsNullOrEmpty(domainEvent.RecordId))
        {
            return;
        }

        List<WorkflowDefinition> candidates;
        lock (_lock)
        {
            candidates = _workflows.Values
                .Where(w => w.Enabled &&
                            string.Equals(w.ObjectTypeId, domainEvent.ObjectTypeId, StringComparison.OrdinalIgnoreCase) &&
                            w.Trigger.EventTypes.Any(et => string.Equals(et, domainEvent.EventType, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        if (candidates.Count == 0) return;

        var record = _records.TryGet(domainEvent.ObjectTypeId, domainEvent.RecordId);
        if (record is null) return;

        foreach (var wf in candidates)
        {
            if (!wf.AllowReEnrollment)
            {
                lock (_lock)
                {
                    if (_enrolledRecords.TryGetValue(wf.Id, out var enrolled) && enrolled.Contains(domainEvent.RecordId))
                    {
                        continue;
                    }
                }
            }

            var predicate = _filterCompiler.CompilePredicate(wf.ObjectTypeId, wf.Trigger.FilterGroups);
            if (!predicate(record))
            {
                continue;
            }

            if (!context.TryMarkRuleExecution(domainEvent.ObjectTypeId, domainEvent.RecordId, $"wf:{wf.Id}"))
            {
                continue;
            }

            ExecuteWorkflow(wf, domainEvent.RecordId, context.CorrelationId, domainEvent.EventId, domainEvent.Depth + 1, enforceSingleEnrollment: true);
        }
    }

    public WorkflowExecutionLogEntry? EnrollManually(string workflowId, string recordId)
    {
        using var _ = _gate.EnterRead();
        WorkflowDefinition? wf;
        lock (_lock) _workflows.TryGetValue(workflowId, out wf);
        if (wf is null) return null;

        var record = _records.TryGet(wf.ObjectTypeId, recordId);
        if (record is null) return null;

        return ExecuteWorkflow(wf, recordId, Guid.NewGuid().ToString("N"), causationId: null, depth: 0);
    }

    public int ProcessDueDelays()
    {
        using var _ = _gate.EnterRead();
        var now = _clock.GetUtcNow();
        var due = new List<(WorkflowDefinition Workflow, WorkflowExecutionLogEntry Execution, List<WorkflowContinuationFrame> Frames)>();

        lock (_lock)
        {
            foreach (var exec in _executions)
            {
                if (exec.Status != "WaitingDelay" || !exec.ResumeAt.HasValue || exec.ResumeAt.Value > now)
                {
                    continue;
                }

                if (!_workflows.TryGetValue(exec.WorkflowId, out var wf))
                {
                    exec.Status = "Cancelled";
                    exec.ResumeAt = null;
                    exec.PendingFrames.Clear();
                    exec.CompletedAt = now;
                    continue;
                }

                exec.Status = "Running";
                exec.ResumeAt = null;
                var frames = exec.PendingFrames.Count > 0
                    ? new List<WorkflowContinuationFrame>(exec.PendingFrames)
                    : [new WorkflowContinuationFrame { Actions = wf.Actions, NextIndex = exec.CurrentStepIndex }];
                exec.PendingFrames.Clear();
                due.Add((wf, exec, frames));
            }
        }

        foreach (var (wf, exec, frames) in due)
        {
            RunFrames(wf, exec, frames, exec.CorrelationId ?? Guid.NewGuid().ToString("N"), causationId: null, exec.Depth);
        }

        lock (_lock)
        {
            ScheduleNextDelayLocked();
        }

        return due.Count;
    }

    private void OnClockAdvanced(DateTimeOffset newNow) => ProcessDueDelays();

    private void OnClockUnfrozen() => ProcessDueDelays();

    private void ScheduleNextDelayLocked()
    {
        if (_disposed || _clock.IsFrozen)
        {
            _delayTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        DateTimeOffset? earliest = null;
        foreach (var exec in _executions)
        {
            if (exec.Status == "WaitingDelay" && exec.ResumeAt.HasValue)
            {
                if (!earliest.HasValue || exec.ResumeAt.Value < earliest.Value)
                {
                    earliest = exec.ResumeAt.Value;
                }
            }
        }

        if (!earliest.HasValue)
        {
            _delayTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        var remaining = earliest.Value - _clock.GetUtcNow();
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }
        else if (remaining > TimeSpan.FromMilliseconds(int.MaxValue - 1))
        {
            remaining = TimeSpan.FromMilliseconds(int.MaxValue - 1);
        }

        if (_delayTimer is null)
        {
            using (ExecutionContext.SuppressFlow())
            {
                _delayTimer = new Timer(_ =>
                {
                    try
                    {
                        if (!_disposed && !_clock.IsFrozen)
                        {
                            ProcessDueDelays();
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }, null, remaining, Timeout.InfiniteTimeSpan);
            }
        }
        else
        {
            _delayTimer.Change(remaining, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _delayTimer?.Dispose();
            _delayTimer = null;
        }

        _clock.ClockAdvanced -= OnClockAdvanced;
        _clock.ClockUnfrozen -= OnClockUnfrozen;
    }

    private WorkflowExecutionLogEntry? ExecuteWorkflow(
        WorkflowDefinition wf,
        string recordId,
        string correlationId,
        string? causationId,
        int depth,
        bool enforceSingleEnrollment = false)
    {
        var execution = new WorkflowExecutionLogEntry
        {
            ExecutionId = Guid.NewGuid().ToString("N"),
            WorkflowId = wf.Id,
            WorkflowName = wf.Name,
            ObjectTypeId = wf.ObjectTypeId,
            RecordId = recordId,
            Status = "Running",
            CorrelationId = correlationId,
            Depth = depth,
            StartedAt = _clock.GetUtcNow()
        };

        lock (_lock)
        {
            if (!_enrolledRecords.TryGetValue(wf.Id, out var enrolled))
            {
                enrolled = new HashSet<string>(StringComparer.Ordinal);
                _enrolledRecords[wf.Id] = enrolled;
            }

            if (enforceSingleEnrollment && !wf.AllowReEnrollment && !enrolled.Add(recordId))
            {
                return null;
            }

            enrolled.Add(recordId);
            _executions.Add(execution);
            TrimExecutionHistoryLocked();
        }

        _eventBus.Publish(
            "workflow.enrolled",
            ChangeAttribution.Workflow,
            wf.ObjectTypeId,
            recordId,
            new Dictionary<string, string?> { ["workflowId"] = wf.Id, ["workflowName"] = wf.Name, ["executionId"] = execution.ExecutionId },
            correlationId: correlationId,
            causationId: causationId,
            depth: depth);

        RunFrames(
            wf,
            execution,
            [new WorkflowContinuationFrame { Actions = wf.Actions, NextIndex = 0 }],
            correlationId,
            causationId,
            depth);
        return execution;
    }

    private void RunFrames(
        WorkflowDefinition wf,
        WorkflowExecutionLogEntry execution,
        List<WorkflowContinuationFrame> frames,
        string correlationId,
        string? causationId,
        int depth)
    {
        var attribution = new ChangeAttribution("WORKFLOW", $"workflow:{wf.Id}", wf.Name);

        try
        {
            while (frames.Count > 0)
            {
                var topIndex = frames.Count - 1;
                var frame = frames[topIndex];
                frames.RemoveAt(topIndex);

                for (var i = frame.NextIndex; i < frame.Actions.Count; i++)
                {
                    var action = frame.Actions[i];
                    var record = _records.TryGet(wf.ObjectTypeId, execution.RecordId);
                    if (record is null)
                    {
                        execution.Status = "Failed";
                        execution.Error = "Enrolled record no longer exists.";
                        execution.CompletedAt = _clock.GetUtcNow();
                        return;
                    }

                    var actionType = action.Type.ToUpperInvariant();
                    switch (actionType)
                    {
                        case "DELAY":
                            lock (_lock)
                            {
                                execution.CurrentStepIndex = i + 1;
                                execution.PendingFrames = [.. frames];
                                execution.PendingFrames.Add(new WorkflowContinuationFrame
                                {
                                    Actions = frame.Actions,
                                    NextIndex = i + 1
                                });
                                execution.Status = "WaitingDelay";
                                execution.ResumeAt = _clock.GetUtcNow().AddSeconds(Math.Max(1, action.DelaySeconds));
                                execution.StepsExecuted.Add($"DELAY({action.DelaySeconds}s -> resume {execution.ResumeAt:O})");
                                ScheduleNextDelayLocked();
                            }
                            return;

                        case "SET_PROPERTY":
                            if (!string.IsNullOrWhiteSpace(action.PropertyName))
                            {
                                var interpolated = Interpolate(action.Value ?? string.Empty, record);
                                var updateResult = _commandBus.UpdateRecord(
                                    wf.ObjectTypeId,
                                    execution.RecordId,
                                    new Dictionary<string, string?> { [action.PropertyName] = interpolated },
                                    attribution,
                                    correlationId,
                                    causationId,
                                    depth);
                                if (!updateResult.IsSuccess)
                                {
                                    FailExecution(execution, updateResult.ValidationError?.Message ?? $"SET_PROPERTY({action.PropertyName}) was rejected.");
                                    return;
                                }
                                execution.StepsExecuted.Add($"SET_PROPERTY({action.PropertyName}={interpolated})");
                            }
                            break;

                        case "CLEAR_PROPERTY":
                            if (!string.IsNullOrWhiteSpace(action.PropertyName))
                            {
                                var updateResult = _commandBus.UpdateRecord(
                                    wf.ObjectTypeId,
                                    execution.RecordId,
                                    new Dictionary<string, string?> { [action.PropertyName] = string.Empty },
                                    attribution,
                                    correlationId,
                                    causationId,
                                    depth);
                                if (!updateResult.IsSuccess)
                                {
                                    FailExecution(execution, updateResult.ValidationError?.Message ?? $"CLEAR_PROPERTY({action.PropertyName}) was rejected.");
                                    return;
                                }
                                execution.StepsExecuted.Add($"CLEAR_PROPERTY({action.PropertyName})");
                            }
                            break;

                        case "INCREMENT_PROPERTY":
                            if (!string.IsNullOrWhiteSpace(action.PropertyName))
                            {
                                var currentStr = record.GetEffectivePropertyValue(action.PropertyName);
                                var currentVal = decimal.TryParse(currentStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0m;
                                var nextVal = currentVal + (action.Amount ?? 1m);
                                var formatted = nextVal.ToString(CultureInfo.InvariantCulture);
                                var updateResult = _commandBus.UpdateRecord(
                                    wf.ObjectTypeId,
                                    execution.RecordId,
                                    new Dictionary<string, string?> { [action.PropertyName] = formatted },
                                    attribution,
                                    correlationId,
                                    causationId,
                                    depth);
                                if (!updateResult.IsSuccess)
                                {
                                    FailExecution(execution, updateResult.ValidationError?.Message ?? $"INCREMENT_PROPERTY({action.PropertyName}) was rejected.");
                                    return;
                                }
                                execution.StepsExecuted.Add($"INCREMENT_PROPERTY({action.PropertyName}->{formatted})");
                            }
                            break;

                        case "CREATE_RECORD":
                        case "CREATE_TASK":
                            {
                                var targetType = actionType == "CREATE_TASK"
                                    ? "0-27"
                                    : _registry.ResolveOrFallback(action.TargetObjectType ?? "0-27");
                                var props = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                                if (action.Properties is not null)
                                {
                                    foreach (var (k, v) in action.Properties)
                                    {
                                        props[k] = v is null ? null : Interpolate(v, record);
                                    }
                                }
                                if (actionType == "CREATE_TASK" && !props.ContainsKey("hs_task_subject") && !string.IsNullOrWhiteSpace(action.Subject))
                                {
                                    props["hs_task_subject"] = Interpolate(action.Subject, record);
                                }

                                var createdResult = _commandBus.CreateRecord(
                                    targetType,
                                    props,
                                    attribution: attribution,
                                    correlationId: correlationId,
                                    causationId: causationId,
                                    depth: depth);
                                if (!createdResult.IsSuccess || createdResult.Value is null)
                                {
                                    FailExecution(execution, createdResult.ValidationError?.Message ?? $"{actionType}({targetType}) was rejected.");
                                    return;
                                }

                                if (action.AssociateWithEnrolled)
                                {
                                    var assocTypeId = _associations.ResolveTypeId(
                                        wf.ObjectTypeId,
                                        targetType,
                                        $"{wf.ObjectTypeId}_to_{targetType}");
                                    _commandBus.CreateAssociation(
                                        wf.ObjectTypeId,
                                        execution.RecordId,
                                        targetType,
                                        createdResult.Value.Id,
                                        assocTypeId,
                                        attribution: attribution,
                                        correlationId: correlationId,
                                        causationId: causationId,
                                        depth: depth);
                                }
                                execution.StepsExecuted.Add($"{actionType}({targetType}:{createdResult.Value.Id})");
                                break;
                            }

                        case "ADD_TO_LIST":
                            if (!string.IsNullOrWhiteSpace(action.ListId))
                            {
                                _listRepository.AddMemberships(action.ListId, [execution.RecordId]);
                                execution.StepsExecuted.Add($"ADD_TO_LIST({action.ListId})");
                            }
                            break;

                        case "REMOVE_FROM_LIST":
                            if (!string.IsNullOrWhiteSpace(action.ListId))
                            {
                                _listRepository.RemoveMemberships(action.ListId, [execution.RecordId]);
                                execution.StepsExecuted.Add($"REMOVE_FROM_LIST({action.ListId})");
                            }
                            break;

                        case "SEND_EMAIL":
                            {
                                var toProp = string.IsNullOrWhiteSpace(action.ToProperty) ? "email" : action.ToProperty;
                                var toAddr = record.GetEffectivePropertyValue(toProp);
                                var subject = Interpolate(action.Subject ?? $"Workflow: {wf.Name}", record);
                                _outbox.RecordEmail("workflow", action.EmailId ?? wf.Id, toAddr, null, subject, null, null, correlationId);
                                execution.StepsExecuted.Add($"SEND_EMAIL({toAddr})");
                                break;
                            }

                        case "SEND_WEBHOOK":
                            if (!string.IsNullOrWhiteSpace(action.WebhookUrl))
                            {
                                var payload = JsonSerializer.Serialize(new
                                {
                                    workflowId = wf.Id,
                                    objectTypeId = wf.ObjectTypeId,
                                    recordId = execution.RecordId,
                                    properties = record.Properties
                                });
                                var targetUrl = action.WebhookUrl;
                                var workflowId = wf.Id;
                                var (generation, generationToken) = _gate.CaptureGeneration();
                                using (ExecutionContext.SuppressFlow())
                                {
                                    _ = Task.Run(async () =>
                                    {
                                        int? statusCode = null;
                                        string? respBody = null;
                                        string? error = null;
                                        var succeeded = false;

                                        try
                                        {
                                            if (generationToken.IsCancellationRequested || _gate.Generation != generation)
                                            {
                                                return;
                                            }

                                            var client = _httpClientFactory.CreateClient();
                                            using var req = new HttpRequestMessage(HttpMethod.Post, targetUrl)
                                            {
                                                Content = new StringContent(payload, Encoding.UTF8, "application/json")
                                            };
                                            using var resp = await client.SendAsync(req, generationToken);
                                            statusCode = (int)resp.StatusCode;
                                            respBody = await resp.Content.ReadAsStringAsync(generationToken);
                                            succeeded = resp.IsSuccessStatusCode;
                                        }
                                        catch (OperationCanceledException) when (generationToken.IsCancellationRequested || _gate.Generation != generation)
                                        {
                                            return;
                                        }
                                        catch (Exception ex)
                                        {
                                            if (_gate.Generation != generation)
                                            {
                                                return;
                                            }

                                            error = ex.Message;
                                        }

                                        using (await _gate.EnterReadAsync(CancellationToken.None))
                                        {
                                            if (_gate.Generation != generation)
                                            {
                                                return;
                                            }

                                            _outbox.RecordWebhookDelivery(new WebhookDeliveryLogEntry(
                                                Guid.NewGuid().ToString("N"),
                                                $"wf:{workflowId}",
                                                targetUrl,
                                                payload,
                                                new Dictionary<string, string>(),
                                                statusCode,
                                                respBody,
                                                1,
                                                succeeded,
                                                error,
                                                _clock.GetUtcNow(),
                                                correlationId));
                                        }
                                    });
                                }
                                execution.StepsExecuted.Add($"SEND_WEBHOOK({targetUrl})");
                            }
                            break;

                        case "BRANCH":
                            {
                                var branchPred = _filterCompiler.CompilePredicate(wf.ObjectTypeId, action.BranchFilterGroups);
                                var matched = branchPred(record);
                                var nested = matched ? action.ThenActions : action.ElseActions;
                                execution.StepsExecuted.Add($"BRANCH({(matched ? "THEN" : "ELSE")})");
                                if (nested is { Count: > 0 })
                                {
                                    if (i + 1 < frame.Actions.Count)
                                    {
                                        frames.Add(new WorkflowContinuationFrame
                                        {
                                            Actions = frame.Actions,
                                            NextIndex = i + 1
                                        });
                                    }
                                    frames.Add(new WorkflowContinuationFrame
                                    {
                                        Actions = nested,
                                        NextIndex = 0
                                    });
                                    i = frame.Actions.Count; // exit inner loop to execute pushed branch frame first
                                }
                                break;
                            }
                    }
                }
            }

            execution.PendingFrames.Clear();
            execution.CurrentStepIndex = wf.Actions.Count;
            execution.Status = "Completed";
            execution.CompletedAt = _clock.GetUtcNow();

            _eventBus.Publish(
                "workflow.completed",
                attribution,
                wf.ObjectTypeId,
                execution.RecordId,
                new Dictionary<string, string?> { ["workflowId"] = wf.Id, ["executionId"] = execution.ExecutionId },
                correlationId: correlationId,
                causationId: causationId,
                depth: depth);
        }
        catch (Exception ex)
        {
            FailExecution(execution, ex.Message);
        }
    }

    private void FailExecution(WorkflowExecutionLogEntry execution, string error)
    {
        lock (_lock)
        {
            execution.PendingFrames.Clear();
            execution.ResumeAt = null;
            execution.Status = "Failed";
            execution.Error = error;
            execution.CompletedAt = _clock.GetUtcNow();
        }
    }

    private void TrimExecutionHistoryLocked()
    {
        if (_executions.Count <= 500)
        {
            return;
        }

        var excess = _executions.Count - 500;
        for (var idx = 0; idx < _executions.Count && excess > 0;)
        {
            if (_executions[idx].Status is "WaitingDelay" or "Running")
            {
                idx++;
                continue;
            }

            _executions.RemoveAt(idx);
            excess--;
        }
    }

    private static string Interpolate(string template, CrmRecord record) =>
        TokenRegex().Replace(template, match =>
        {
            var key = match.Groups[1].Value.Trim();
            return record.GetEffectivePropertyValue(key) ?? string.Empty;
        });

    [GeneratedRegex(@"\{\{\s*([a-zA-Z0-9_\.]+)\s*\}\}")]
    private static partial Regex TokenRegex();

    // --- Snapshot ---

    private sealed class WorkflowSnapshot
    {
        public long NextWorkflowId { get; set; }
        public List<WorkflowDefinition> Workflows { get; set; } = [];
        public Dictionary<string, List<string>> EnrolledRecords { get; set; } = [];
        public List<WorkflowExecutionLogEntry> Executions { get; set; } = [];
    }

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            return JsonSerializer.SerializeToElement(new WorkflowSnapshot
            {
                NextWorkflowId = _nextWorkflowId,
                Workflows = _workflows.Values.ToList(),
                EnrolledRecords = _enrolledRecords.ToDictionary(kv => kv.Key, kv => kv.Value.ToList()),
                Executions = _executions.ToList()
            });
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        var data = state.Deserialize<WorkflowSnapshot>();
        if (data is null) return;

        lock (_lock)
        {
            _workflows.Clear();
            _enrolledRecords.Clear();
            _executions.Clear();
            _nextWorkflowId = Math.Max(1, data.NextWorkflowId);

            foreach (var wf in data.Workflows)
            {
                _workflows[wf.Id] = wf;
            }

            foreach (var (wfId, recs) in data.EnrolledRecords)
            {
                _enrolledRecords[wfId] = new HashSet<string>(recs, StringComparer.Ordinal);
            }

            _executions.AddRange(data.Executions);
            ScheduleNextDelayLocked();
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _workflows.Clear();
            _enrolledRecords.Clear();
            _executions.Clear();
            _nextWorkflowId = 1;
            ScheduleNextDelayLocked();
        }
    }
}
