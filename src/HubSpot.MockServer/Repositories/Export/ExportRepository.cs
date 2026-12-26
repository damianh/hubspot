using System.Globalization;
using DamianH.HubSpot.MockServer.Repositories.Import;

namespace DamianH.HubSpot.MockServer.Repositories.Export;

internal class ExportRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, ExportJob> _exports = new();
    private readonly Dictionary<string, byte[]> _exportFiles = new();

    public ExportRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public ExportJob CreateExport(string exportName, string exportType, string objectType,
        List<string>? properties = null, string? format = null, DateTimeOffset? startDate = null, DateTimeOffset? endDate = null)
    {
        var exportId = GenerateExportId();
        var now = _timeProvider.GetUtcNow();
        var job = new ExportJob
        {
            Id = exportId,
            Status = ExportStatus.PROCESSING,
            CreatedAt = now,
            StartedAt = now,
            ExportName = exportName,
            ExportType = exportType,
            Format = format ?? "CSV",
            ObjectType = objectType,
            Properties = properties ?? []
        };

        lock (_lock)
        {
            _exports[exportId] = job;
        }

        // Start async processing simulation
        _ = Task.Run(() => ProcessExport(exportId));

        return job;
    }

    public ExportJob? GetExport(string exportId)
    {
        lock (_lock)
        {
            return _exports.GetValueOrDefault(exportId);
        }
    }

    public PagedResult<ExportJob> ListExports(string? after = null, int limit = 10)
    {
        lock (_lock)
        {
            var exports = _exports.Values.OrderByDescending(e => e.CreatedAt).ToList();

            var startIndex = 0;
            if (!string.IsNullOrEmpty(after))
            {
                var afterIndex = exports.FindIndex(e => e.Id == after);
                if (afterIndex >= 0)
                {
                    startIndex = afterIndex + 1;
                }
            }

            var results = exports.Skip(startIndex).Take(limit).ToList();
            var hasMore = startIndex + limit < exports.Count;
            var nextAfter = hasMore && results.Count > 0 ? results[^1].Id : null;

            return new PagedResult<ExportJob>
            {
                Results = results,
                Paging = new PagingInfo
                {
                    Next = nextAfter != null ? new NextPageInfo { After = nextAfter } : null
                }
            };
        }
    }

    public ExportJob? CancelExport(string exportId)
    {
        lock (_lock)
        {
            if (!_exports.TryGetValue(exportId, out var job))
            {
                return null;
            }

            if (job.Status == ExportStatus.PROCESSING)
            {
                job.Status = ExportStatus.CANCELED;
                job.CompletedAt = _timeProvider.GetUtcNow();
            }

            return job;
        }
    }

    public byte[]? GetExportFile(string exportId)
    {
        lock (_lock)
        {
            return _exportFiles.GetValueOrDefault(exportId);
        }
    }

    private void ProcessExport(string exportId)
    {
        lock (_lock)
        {
            if (!_exports.TryGetValue(exportId, out var job) || job.Status == ExportStatus.CANCELED)
            {
                return;
            }

            // Generate mock CSV content
            var csv = GenerateMockCsvData(job.ObjectType, job.Properties);
            _exportFiles[exportId] = System.Text.Encoding.UTF8.GetBytes(csv);

            job.Status = ExportStatus.COMPLETE;
            job.CompletedAt = _timeProvider.GetUtcNow();
        }
    }

    private string GenerateMockCsvData(string objectType, List<string> properties)
    {
        // Generate header
        var columns = properties.Count > 0
            ? properties
            : ["id", "createdAt", "updatedAt", "name", "email"];

        var header = string.Join(",", columns);
        var rows = new List<string> { header };

        // Generate 10 mock rows
        for (var i = 1; i <= 10; i++)
        {
            var i1 = i;
            var values = columns.Select(col => col.ToLower(CultureInfo.InvariantCulture) switch
            {
                "id" => $"{objectType.ToLower(CultureInfo.InvariantCulture)}-{i1}",
                "createdat" => _timeProvider.GetUtcNow().AddDays(-i1).ToString("o"),
                "updatedat" => _timeProvider.GetUtcNow().ToString("o"),
                "name" => $"Sample {objectType} {i1}",
                "email" => $"sample{i1}@example.com",
                _ => $"value-{i1}"
            });
            rows.Add(string.Join(",", values));
        }

        return string.Join("\n", rows);
    }

    private static int _exportIdCounter;

    private static string GenerateExportId() =>
        Interlocked.Increment(ref _exportIdCounter).ToString(CultureInfo.InvariantCulture);
}
