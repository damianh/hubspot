namespace DamianH.HubSpot.MockServer.Repositories.Pipeline;

/// <summary>
/// Repository for managing pipelines and their stages
/// </summary>
internal class PipelineRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Pipeline> _pipelines = new();
    private readonly Dictionary<string, PipelineStage> _stages = new();
    private int _nextPipelineId = 1;
    private int _nextStageId = 1;

    public record PipelineStage(
        string Id,
        string PipelineId,
        string Label,
        int DisplayOrder = 0,
        Dictionary<string, string>? Metadata = null,
        DateTime CreatedAt = default,
        DateTime UpdatedAt = default);

    public PipelineRepository(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        SeedDefaultPipelines();
    }

    private void SeedDefaultPipelines()
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // Default Sales Pipeline for Deals
        var dealsPipeline = new Pipeline("default", "Sales Pipeline", "deals", 0, now, now);
        _pipelines[GetPipelineKey("deals", "default")] = dealsPipeline;

        // Deal stages
        AddStage(new PipelineStage("appointmentscheduled", "default", "Appointment Scheduled", 0, null, now, now));
        AddStage(new PipelineStage("qualifiedtobuy", "default", "Qualified to Buy", 1, null, now, now));
        AddStage(new PipelineStage("presentationscheduled", "default", "Presentation Scheduled", 2, null, now, now));
        AddStage(new PipelineStage("decisionmakerboughtin", "default", "Decision Maker Bought-In", 3, null, now, now));
        AddStage(new PipelineStage("contractsent", "default", "Contract Sent", 4, null, now, now));
        AddStage(new PipelineStage("closedwon", "default", "Closed Won", 5, new Dictionary<string, string> { ["isClosed"] = "true" }, now, now));
        AddStage(new PipelineStage("closedlost", "default", "Closed Lost", 6, new Dictionary<string, string> { ["isClosed"] = "true" }, now, now));

        // Default Support Pipeline for Tickets
        var ticketsPipeline = new Pipeline("0", "Support Pipeline", "tickets", 0, now, now);
        _pipelines[GetPipelineKey("tickets", "0")] = ticketsPipeline;

        // Ticket stages
        AddStage(new PipelineStage("1", "0", "New", 0, null, now, now));
        AddStage(new PipelineStage("2", "0", "Waiting on contact", 1, null, now, now));
        AddStage(new PipelineStage("3", "0", "Waiting on us", 2, null, now, now));
        AddStage(new PipelineStage("4", "0", "Closed", 3, new Dictionary<string, string> { ["isClosed"] = "true" }, now, now));
    }

    public Pipeline? GetPipeline(string objectType, string pipelineId)
    {
        lock (_lock)
        {
            var key = GetPipelineKey(objectType, pipelineId);
            return _pipelines.GetValueOrDefault(key);
        }
    }

    public IReadOnlyList<Pipeline> GetPipelines(string objectType)
    {
        lock (_lock)
        {
            return _pipelines.Values
                .Where(p => p.ObjectType == objectType)
                .OrderBy(p => p.DisplayOrder)
                .ThenBy(p => p.Label)
                .ToList();
        }
    }

    public Pipeline CreatePipeline(
        string objectType,
        string label,
        int displayOrder = 0)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var id = (++_nextPipelineId).ToString();
            var pipeline = new Pipeline(id, label, objectType, displayOrder, now, now);

            var key = GetPipelineKey(objectType, id);
            _pipelines[key] = pipeline;
            return pipeline;
        }
    }

    public Pipeline? UpdatePipeline(
        string objectType,
        string pipelineId,
        string? label = null,
        int? displayOrder = null)
    {
        lock (_lock)
        {
            var key = GetPipelineKey(objectType, pipelineId);
            if (!_pipelines.TryGetValue(key, out var existing))
            {
                return null;
            }

            var updated = existing with
            {
                Label = label ?? existing.Label,
                DisplayOrder = displayOrder ?? existing.DisplayOrder,
                UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime
            };

            _pipelines[key] = updated;
            return updated;
        }
    }

    public bool DeletePipeline(string objectType, string pipelineId)
    {
        lock (_lock)
        {
            // Delete all stages in this pipeline
            var stagesToDelete = _stages.Values
                .Where(s => s.PipelineId == pipelineId)
                .ToList();

            foreach (var stage in stagesToDelete)
            {
                var stageKey = GetStageKey(pipelineId, stage.Id);
                _stages.Remove(stageKey);
            }

            var key = GetPipelineKey(objectType, pipelineId);
            return _pipelines.Remove(key);
        }
    }

    public PipelineStage? GetStage(string pipelineId, string stageId)
    {
        lock (_lock)
        {
            var key = GetStageKey(pipelineId, stageId);
            return _stages.GetValueOrDefault(key);
        }
    }

    public IReadOnlyList<PipelineStage> GetStages(string pipelineId)
    {
        lock (_lock)
        {
            return _stages.Values
                .Where(s => s.PipelineId == pipelineId)
                .OrderBy(s => s.DisplayOrder)
                .ThenBy(s => s.Label)
                .ToList();
        }
    }

    public PipelineStage CreateStage(
        string pipelineId,
        string label,
        int displayOrder = 0,
        Dictionary<string, string>? metadata = null)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var id = (++_nextStageId).ToString();
            var stage = new PipelineStage(id, pipelineId, label, displayOrder, metadata, now, now);

            AddStage(stage);
            return stage;
        }
    }

    public PipelineStage? UpdateStage(
        string pipelineId,
        string stageId,
        string? label = null,
        int? displayOrder = null,
        Dictionary<string, string>? metadata = null)
    {
        lock (_lock)
        {
            var key = GetStageKey(pipelineId, stageId);
            if (!_stages.TryGetValue(key, out var existing))
            {
                return null;
            }

            var updated = existing with
            {
                Label = label ?? existing.Label,
                DisplayOrder = displayOrder ?? existing.DisplayOrder,
                Metadata = metadata ?? existing.Metadata,
                UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime
            };

            AddStage(updated);
            return updated;
        }
    }

    public bool DeleteStage(string pipelineId, string stageId)
    {
        lock (_lock)
        {
            var key = GetStageKey(pipelineId, stageId);
            return _stages.Remove(key);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _pipelines.Clear();
            _stages.Clear();
            _nextPipelineId = 1;
            _nextStageId = 1;
            SeedDefaultPipelines();
        }
    }

    private void AddStage(PipelineStage stage)
    {
        var key = GetStageKey(stage.PipelineId, stage.Id);
        _stages[key] = stage;
    }

    private static string GetPipelineKey(string objectType, string pipelineId) => $"{objectType}:{pipelineId}";

    private static string GetStageKey(string pipelineId, string stageId) => $"{pipelineId}:{stageId}";
}

internal record Pipeline(
    string Id,
    string Label,
    string ObjectType,
    int DisplayOrder = 0,
    DateTime CreatedAt = default,
    DateTime UpdatedAt = default);
