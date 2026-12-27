namespace DamianH.HubSpot.MockServer.Repositories.SourceCode;

internal class SourceCodeRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, SourceCodeFile> _files = new();
    private int _nextId = 1;

    public SourceCodeRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public SourceCodeFile Create(SourceCodeFile file)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            file.Id = (_nextId++).ToString();
            file.CreatedAt = now;
            file.UpdatedAt = now;
            _files[file.Path ?? file.Id] = file;
            return file;
        }
    }

    public SourceCodeFile? GetByPath(string path)
    {
        lock (_lock)
        {
            return _files.GetValueOrDefault(path);
        }
    }

    public List<SourceCodeFile> GetAll()
    {
        lock (_lock)
        {
            return _files.Values.OrderBy(f => f.Path).ToList();
        }
    }

    public SourceCodeFile? Update(string path, SourceCodeFile updatedFile)
    {
        lock (_lock)
        {
            if (!_files.ContainsKey(path))
            {
                return null;
            }

            updatedFile.Path = path;
            updatedFile.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            _files[path] = updatedFile;
            return updatedFile;
        }
    }

    public bool Delete(string path)
    {
        lock (_lock)
        {
            return _files.Remove(path);
        }
    }

    public int Count()
    {
        lock (_lock)
        {
            return _files.Count;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _files.Clear();
            _nextId = 1;
        }
    }
}
