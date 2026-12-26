namespace DamianH.HubSpot.MockServer.Repositories.HubDb;

internal class HubDbRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, HubDbTable> _tables = new();
    private readonly Dictionary<string, Dictionary<string, HubDbRow>> _rows = new();
    private int _nextTableId = 1;
    private readonly Dictionary<string, int> _nextRowIds = new();

    public HubDbRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public HubDbTable CreateTable(HubDbTable table)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            table.Id = (_nextTableId++).ToString();
            table.CreatedAt = now;
            table.UpdatedAt = now;
            _tables[table.Id] = table;
            _rows[table.Id] = new Dictionary<string, HubDbRow>();
            _nextRowIds[table.Id] = 1;
            return table;
        }
    }

    public HubDbTable? GetTableById(string id)
    {
        lock (_lock)
        {
            return _tables.GetValueOrDefault(id);
        }
    }

    public List<HubDbTable> GetAllTables(int offset = 0, int limit = 100)
    {
        lock (_lock)
        {
            return _tables.Values
                .OrderBy(t => t.Name)
                .Skip(offset)
                .Take(limit)
                .ToList();
        }
    }

    public HubDbTable? UpdateTable(string id, HubDbTable updatedTable)
    {
        lock (_lock)
        {
            if (!_tables.ContainsKey(id))
            {
                return null;
            }

            updatedTable.Id = id;
            updatedTable.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            _tables[id] = updatedTable;
            return updatedTable;
        }
    }

    public bool DeleteTable(string id)
    {
        lock (_lock)
        {
            var removed = _tables.Remove(id);
            if (removed)
            {
                _rows.Remove(id);
                _nextRowIds.Remove(id);
            }
            return removed;
        }
    }

    public HubDbRow CreateRow(string tableId, HubDbRow row)
    {
        lock (_lock)
        {
            if (!_tables.ContainsKey(tableId))
            {
                throw new InvalidOperationException($"Table {tableId} not found");
            }

            if (!_nextRowIds.ContainsKey(tableId))
            {
                _nextRowIds[tableId] = 1;
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            row.Id = (_nextRowIds[tableId]++).ToString();
            row.CreatedAt = now;
            row.UpdatedAt = now;
            _rows[tableId][row.Id] = row;
            return row;
        }
    }

    public HubDbRow? GetRowById(string tableId, string rowId)
    {
        lock (_lock)
        {
            return _rows.GetValueOrDefault(tableId)?.GetValueOrDefault(rowId);
        }
    }

    public List<HubDbRow> GetAllRows(string tableId, int offset = 0, int limit = 100)
    {
        lock (_lock)
        {
            if (!_rows.TryGetValue(tableId, out var tableRows))
            {
                return [];
            }

            return tableRows.Values
                .OrderBy(r => r.Id)
                .Skip(offset)
                .Take(limit)
                .ToList();
        }
    }

    public HubDbRow? UpdateRow(string tableId, string rowId, HubDbRow updatedRow)
    {
        lock (_lock)
        {
            if (!_rows.TryGetValue(tableId, out var tableRowsForUpdate) || !tableRowsForUpdate.ContainsKey(rowId))
            {
                return null;
            }

            updatedRow.Id = rowId;
            updatedRow.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            tableRowsForUpdate[rowId] = updatedRow;
            return updatedRow;
        }
    }

    public bool DeleteRow(string tableId, string rowId)
    {
        lock (_lock)
        {
            return _rows.GetValueOrDefault(tableId)?.Remove(rowId) ?? false;
        }
    }

    public int GetTableCount()
    {
        lock (_lock)
        {
            return _tables.Count;
        }
    }

    public int GetRowCount(string tableId)
    {
        lock (_lock)
        {
            return _rows.GetValueOrDefault(tableId)?.Count ?? 0;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _tables.Clear();
            _rows.Clear();
            _nextRowIds.Clear();
            _nextTableId = 1;
        }
    }
}
