using System.Security.Cryptography;
using System.Text;

namespace DamianH.HubSpot.MockServer.Webhooks;

public static class WebhookSignatureV3
{
    public static string Compute(string clientSecret, string httpMethod, string requestUri, string requestBody, string timestampMs)
    {
        var source = $"{httpMethod.ToUpperInvariant()}{requestUri}{requestBody}{timestampMs}";
        var keyBytes = Encoding.UTF8.GetBytes(clientSecret);
        var sourceBytes = Encoding.UTF8.GetBytes(source);
        var hash = HMACSHA256.HashData(keyBytes, sourceBytes);
        return Convert.ToBase64String(hash);
    }

    public static bool Verify(string clientSecret, string httpMethod, string requestUri, string requestBody, string timestampMs, string providedSignature)
    {
        var expected = Compute(clientSecret, httpMethod, requestUri, requestBody, timestampMs);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(providedSignature);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }
}
