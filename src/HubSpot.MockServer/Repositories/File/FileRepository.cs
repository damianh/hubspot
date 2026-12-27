using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Repositories.File;

internal class FileRepository : ISnapshotParticipant
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, FileMetadata> _files = new();
    private long _nextFileId = 1;

    public int Order => 60;
    public string SnapshotKey => "files";

    public FileRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public FileMetadata UploadFile(string fileName, string contentType, byte[] content)
    {
        lock (_lock)
        {
            var id = _nextFileId++;
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var file = new FileMetadata
            {
                Id = id.ToString(),
                Name = fileName,
                Type = contentType,
                Extension = Path.GetExtension(fileName).TrimStart('.'),
                Size = content.Length,
                Content = content,
                CreatedAt = now,
                UpdatedAt = now,
                Url = $"https://mock.hubspot.com/files/{id}/{fileName}"
            };

            _files[file.Id] = file;
            return file;
        }
    }

    public FileMetadata? GetFile(string fileId)
    {
        lock (_lock)
        {
            return _files.GetValueOrDefault(fileId);
        }
    }

    public IEnumerable<FileMetadata> GetAllFiles()
    {
        lock (_lock)
        {
            return _files.Values.ToList();
        }
    }

    public FileMetadata? UpdateFile(string fileId, string? newName)
    {
        lock (_lock)
        {
            if (!_files.TryGetValue(fileId, out var file))
            {
                return null;
            }

            if (newName != null)
            {
                file.Name = newName;
                file.Extension = Path.GetExtension(newName).TrimStart('.');
                file.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            }

            return file;
        }
    }

    public bool DeleteFile(string fileId)
    {
        lock (_lock)
        {
            return _files.Remove(fileId);
        }
    }

    public byte[]? GetFileContent(string fileId)
    {
        lock (_lock)
        {
            return _files.TryGetValue(fileId, out var file) ? file.Content : null;
        }
    }

    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            var dto = new FileRepositorySnapshot(_nextFileId, _files.Values.ToList());
            return JsonSerializer.SerializeToElement(dto, SnapshotOptions);
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        var dto = state.Deserialize<FileRepositorySnapshot>(SnapshotOptions);
        lock (_lock)
        {
            _files.Clear();
            _nextFileId = 1;
            if (dto is null) return;

            _nextFileId = Math.Max(1, dto.NextFileId);
            foreach (var file in dto.Files)
            {
                if (!string.IsNullOrEmpty(file.Id))
                {
                    _files[file.Id] = file;
                }
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _files.Clear();
            _nextFileId = 1;
        }
    }

    private sealed record FileRepositorySnapshot(long NextFileId, List<FileMetadata> Files);
}
