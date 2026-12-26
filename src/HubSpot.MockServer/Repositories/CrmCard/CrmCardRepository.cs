using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Repositories.CrmCard;

internal class CrmCardRepository : ISnapshotParticipant
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, List<JsonElement>> _cardsByApp = new();
    private int _nextId;

    public CrmCardRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public string SnapshotKey => "crmCards";

    public IReadOnlyDictionary<string, List<JsonElement>> GetAllCardsByApp()
    {
        lock (_lock)
        {
            return _cardsByApp.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
        }
    }

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            return JsonSerializer.SerializeToElement(new
            {
                nextId = _nextId,
                cardsByApp = _cardsByApp.ToDictionary(kv => kv.Key, kv => kv.Value.ToList())
            });
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        lock (_lock)
        {
            Reset();
            if (state.TryGetProperty("nextId", out var nid) && nid.TryGetInt32(out var idVal)) _nextId = idVal;
            if (state.TryGetProperty("cardsByApp", out var cEl) && cEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var appProp in cEl.EnumerateObject())
                {
                    if (appProp.Value.ValueKind == JsonValueKind.Array)
                    {
                        _cardsByApp[appProp.Name] = appProp.Value.EnumerateArray().Select(e => e.Clone()).ToList();
                    }
                }
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _cardsByApp.Clear();
            _nextId = 0;
        }
    }

    public Task<List<JsonElement>> GetCardsAsync(string appId)
    {
        lock (_lock)
        {
            var cards = _cardsByApp.TryGetValue(appId, out var list) ? list.ToList() : [];
            return Task.FromResult(cards);
        }
    }

    public Task<JsonElement> CreateCardAsync(string appId, JsonElement body)
    {
        lock (_lock)
        {
            var cardId = (++_nextId).ToString();
            var card = CreateCardObject(cardId, appId, body);

            if (!_cardsByApp.TryGetValue(appId, out var cards))
            {
                cards = [];
                _cardsByApp[appId] = cards;
            }
            cards.Add(card);

            return Task.FromResult(card);
        }
    }

    public Task<JsonElement?> UpdateCardAsync(string appId, string cardId, JsonElement body)
    {
        lock (_lock)
        {
            if (!_cardsByApp.TryGetValue(appId, out var cards))
            {
                return Task.FromResult<JsonElement?>(null);
            }

            var index = cards.FindIndex(c =>
                c.TryGetProperty("id", out var id) && id.GetString() == cardId);

            if (index == -1)
            {
                return Task.FromResult<JsonElement?>(null);
            }

            var existingCard = cards[index];
            var updatedCard = MergeCard(existingCard, body);
            cards[index] = updatedCard;

            return Task.FromResult<JsonElement?>(updatedCard);
        }
    }

    public Task DeleteCardAsync(string appId, string cardId)
    {
        lock (_lock)
        {
            if (_cardsByApp.TryGetValue(appId, out var cards))
            {
                var index = cards.FindIndex(c =>
                    c.TryGetProperty("id", out var id) && id.GetString() == cardId);
                if (index != -1)
                {
                    cards.RemoveAt(index);
                }
            }
        }

        return Task.CompletedTask;
    }

    public Task<JsonElement?> GetCardAsync(string appId, string cardId)
    {
        lock (_lock)
        {
            if (!_cardsByApp.TryGetValue(appId, out var cards))
            {
                return Task.FromResult<JsonElement?>(null);
            }

            var card = cards.FirstOrDefault(c =>
                c.TryGetProperty("id", out var id) && id.GetString() == cardId);

            return Task.FromResult(card.ValueKind != JsonValueKind.Undefined ? (JsonElement?)card : null);
        }
    }

    private JsonElement CreateCardObject(string cardId, string appId, JsonElement body)
    {
        var card = new Dictionary<string, object?>
        {
            ["id"] = cardId,
            ["appId"] = appId,
            ["title"] = body.TryGetProperty("title", out var title) ? title.GetString() : "Untitled Card",
            ["createdAt"] = _timeProvider.GetUtcNow(),
            ["updatedAt"] = _timeProvider.GetUtcNow()
        };

        if (body.TryGetProperty("fetch", out var fetch))
        {
            card["fetch"] = JsonSerializer.Deserialize<object>(fetch.GetRawText());
        }

        if (body.TryGetProperty("display", out var display))
        {
            card["display"] = JsonSerializer.Deserialize<object>(display.GetRawText());
        }

        if (body.TryGetProperty("actions", out var actions))
        {
            card["actions"] = JsonSerializer.Deserialize<object>(actions.GetRawText());
        }

        return JsonSerializer.SerializeToElement(card);
    }

    private JsonElement MergeCard(JsonElement existing, JsonElement updates)
    {
        var card = JsonSerializer.Deserialize<Dictionary<string, object?>>(existing.GetRawText())
            ?? new Dictionary<string, object?>();

        if (updates.TryGetProperty("title", out var title))
        {
            card["title"] = title.GetString();
        }

        if (updates.TryGetProperty("fetch", out var fetch))
        {
            card["fetch"] = JsonSerializer.Deserialize<object>(fetch.GetRawText());
        }

        if (updates.TryGetProperty("display", out var display))
        {
            card["display"] = JsonSerializer.Deserialize<object>(display.GetRawText());
        }

        if (updates.TryGetProperty("actions", out var actions))
        {
            card["actions"] = JsonSerializer.Deserialize<object>(actions.GetRawText());
        }

        card["updatedAt"] = _timeProvider.GetUtcNow();

        return JsonSerializer.SerializeToElement(card);
    }
}
