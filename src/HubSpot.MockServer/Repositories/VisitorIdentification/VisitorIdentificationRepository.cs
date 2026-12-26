using System.Security.Cryptography;

namespace DamianH.HubSpot.MockServer.Repositories.VisitorIdentification;

internal class VisitorIdentificationRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, VisitorTokenData> _tokens = new();
    private readonly Dictionary<string, string> _visitorToContact = new();
    private long _nextVisitorId = 1;

    public VisitorIdentificationRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public VisitorTokenData GenerateToken(string? email = null)
    {
        var token = GenerateRandomToken();
        lock (_lock)
        {
            var visitorId = (++_nextVisitorId).ToString();
            var now = _timeProvider.GetUtcNow();
            var expiresAt = now.AddHours(24);

            var tokenData = new VisitorTokenData
            {
                Token = token,
                VisitorId = visitorId,
                Email = email,
                CreatedAt = now,
                ExpiresAt = expiresAt
            };

            _tokens[token] = tokenData;

            return tokenData;
        }
    }

    public VisitorTokenData? ValidateToken(string token)
    {
        lock (_lock)
        {
            if (!_tokens.TryGetValue(token, out var tokenData))
            {
                return null;
            }

            if (tokenData.ExpiresAt < _timeProvider.GetUtcNow())
            {
                return null; // Expired
            }

            return tokenData;
        }
    }

    public VisitorTokenData? GetTokenByVisitorId(string visitorId)
    {
        lock (_lock)
        {
            return _tokens.Values.FirstOrDefault(t => t.VisitorId == visitorId);
        }
    }

    public void IdentifyVisitor(string visitorId, string contactId)
    {
        lock (_lock)
        {
            _visitorToContact[visitorId] = contactId;
        }
    }

    public string? GetContactForVisitor(string visitorId)
    {
        lock (_lock)
        {
            return _visitorToContact.GetValueOrDefault(visitorId);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _tokens.Clear();
            _visitorToContact.Clear();
            _nextVisitorId = 1;
        }
    }

    private static string GenerateRandomToken()
    {
        var bytes = new byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
