using System.Security.Cryptography;
using System.Text;

namespace DamianH.HubSpot.MockServer.Webhooks;

public static class WebhookSignatureV3
{
    public static string Compute(string clientSecret, string httpMethod, string requestUri, string requestBody, string timestampMs)
    {
        var normalizedUri = DecodeHubSpotUriEscapes(StripFragment(requestUri));
        var source = $"{httpMethod.ToUpperInvariant()}{normalizedUri}{requestBody}{timestampMs}";
        var keyBytes = Encoding.UTF8.GetBytes(clientSecret);
        var sourceBytes = Encoding.UTF8.GetBytes(source);
        var hash = HMACSHA256.HashData(keyBytes, sourceBytes);
        return Convert.ToBase64String(hash);
    }

    private static string StripFragment(string uri)
    {
        if (string.IsNullOrEmpty(uri))
        {
            return uri;
        }

        var hashIndex = uri.IndexOf('#', StringComparison.Ordinal);
        return hashIndex >= 0 ? uri[..hashIndex] : uri;
    }

    private static string DecodeHubSpotUriEscapes(string uri)
    {
        if (string.IsNullOrEmpty(uri) || !uri.Contains('%', StringComparison.Ordinal))
        {
            return uri;
        }

        // HubSpot Request Validation v3 decodes specific percent-encoded URI delimiters before hashing.
        return uri
            .Replace("%3A", ":", StringComparison.OrdinalIgnoreCase)
            .Replace("%2F", "/", StringComparison.OrdinalIgnoreCase)
            .Replace("%3F", "?", StringComparison.OrdinalIgnoreCase)
            .Replace("%40", "@", StringComparison.OrdinalIgnoreCase)
            .Replace("%21", "!", StringComparison.OrdinalIgnoreCase)
            .Replace("%24", "$", StringComparison.OrdinalIgnoreCase)
            .Replace("%27", "'", StringComparison.OrdinalIgnoreCase)
            .Replace("%28", "(", StringComparison.OrdinalIgnoreCase)
            .Replace("%29", ")", StringComparison.OrdinalIgnoreCase)
            .Replace("%2A", "*", StringComparison.OrdinalIgnoreCase)
            .Replace("%2C", ",", StringComparison.OrdinalIgnoreCase)
            .Replace("%3B", ";", StringComparison.OrdinalIgnoreCase);
    }

    public static bool Verify(string clientSecret, string httpMethod, string requestUri, string requestBody, string timestampMs, string providedSignature)
    {
        var expected = Compute(clientSecret, httpMethod, requestUri, requestBody, timestampMs);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(providedSignature);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }
}
