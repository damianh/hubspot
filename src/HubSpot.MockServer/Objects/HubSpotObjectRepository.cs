namespace DamianH.HubSpot.MockServer.Objects;

internal class HubSpotObjectRepository(HubSpotObjectIdGenerator idGenerator, TimeProvider timeProvider)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<HubSpotObjectId, HubSpotObjectData> _objectsById = new();

    public HubSpotObject Create(NewHubSpotObject newHubSpotObject)
    {
        lock (_lock)
        {
            var id = idGenerator.Generate();
            var now = timeProvider.GetUtcNow();
            var data = new HubSpotObjectData
            {
                Id = id.Value,
                CreatedAt = now,
                UpdatedAt = now
            };
            foreach (var property in newHubSpotObject.InitialProperties)
            {
                var propertyEntry = new PropertyValueEntryData
                {
                    Timestamp = now,
                    Value = property.Value,
                    SourceId = "mock",
                    SourceLabel = "mock",
                    SourceType = "mock"
                };
                data.Properties.Add(property.Key, [propertyEntry]);
            }

            _objectsById.Add(id, data);

            return HubSpotObject.Load(
                data.Id,
                data.CreatedAt,
                data.UpdatedAt,
                data.Archived,
                data.ArchivedAt,
                data.Properties);
        }
    }

    public HubSpotObject Update(HubSpotObject hubSpotObject)
    {
        lock (_lock)
        {
            var id = hubSpotObject.Id;
            var dirtyProperties = hubSpotObject.Properties.Where(p => p.Value.IsDirty).ToArray();
            var now = timeProvider.GetUtcNow();
            if (dirtyProperties.Length == 0)
            {
                // No properties have been updated, return the current object
                return GetInternal(id)!;
            }

            var data = _objectsById[hubSpotObject.Id];
            foreach (var property in dirtyProperties)
            {
                var propertyEntry = new PropertyValueEntryData
                {
                    Timestamp = now,
                    Value = property.Value.NewValue!,
                    SourceId = "mock",
                    SourceLabel = "mock",
                    SourceType = "mock"
                };
                if (!data.Properties.TryGetValue(property.Key, out var propertyEntries))
                {
                    // No previous entries for this property, create a new list
                    data.Properties.Add(property.Key, [propertyEntry]);
                }
                else
                {
                    // Add a new entry to the existing list
                    propertyEntries.Add(propertyEntry);
                }
            }

            data.UpdatedAt = timeProvider.GetUtcNow();

            return GetInternal(id)!;
        }
    }

    public bool TryRead(HubSpotObjectId id, out HubSpotObject? hubSpotObject)
    {
        lock (_lock)
        {
            var retrievedHubSpotObject = GetInternal(id);
            if (retrievedHubSpotObject is null)
            {
                hubSpotObject = null;
                return false;
            }

            hubSpotObject = retrievedHubSpotObject;
            return true;
        }
    }

    public IReadOnlyList<HubSpotObject> List(int limit = 10, int? after = null, bool archived = false)
    {
        lock (_lock)
        {
            var objects = _objectsById.Values
                .Where(o => o.Archived == archived)
                .OrderBy(o => o.Id)
                .ToList();

            var startIndex = 0;
            if (after.HasValue)
            {
                var afterIndex = objects.FindIndex(o => o.Id == after.Value);
                if (afterIndex >= 0)
                {
                    startIndex = afterIndex + 1;
                }
            }

            return objects
                .Skip(startIndex)
                .Take(limit)
                .Select(data => HubSpotObject.Load(
                    data.Id,
                    data.CreatedAt,
                    data.UpdatedAt,
                    data.Archived,
                    data.ArchivedAt,
                    data.Properties))
                .ToList();
        }
    }

    public bool Archive(HubSpotObjectId id)
    {
        lock (_lock)
        {
            if (!_objectsById.TryGetValue(id, out var data))
            {
                return false;
            }

            var archivedData = new HubSpotObjectData
            {
                Id = data.Id,
                CreatedAt = data.CreatedAt,
                UpdatedAt = timeProvider.GetUtcNow(),
                Archived = true,
                ArchivedAt = timeProvider.GetUtcNow()
            };

            foreach (var prop in data.Properties)
            {
                archivedData.Properties[prop.Key] = new List<PropertyValueEntryData>(prop.Value);
            }

            _objectsById[id] = archivedData;
            return true;
        }
    }

    private HubSpotObject? GetInternal(HubSpotObjectId id)
    {
        var found = _objectsById.TryGetValue(id, out var item);
        if (!found)
        {
            return null;
        }

        var hubSpotObject = HubSpotObject.Load(
            item!.Id,
            item.CreatedAt,
            item.UpdatedAt,
            item.Archived,
            item.ArchivedAt,
            item.Properties);
        return hubSpotObject;
    }

    private class HubSpotObjectData
    {
        public required int Id { get; init; }
        public bool Archived { get; init; }
        public DateTimeOffset? ArchivedAt { get; init; }
        public required DateTimeOffset CreatedAt { get; init; }
        public required DateTimeOffset UpdatedAt { get; set; }
        public Dictionary<string, List<PropertyValueEntryData>> Properties { get; } = new();
    }
}
