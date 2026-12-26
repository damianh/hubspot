namespace DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection;

/// <summary>
/// Configuration options for connecting to HubSpot APIs or the HubSpot Simulator.
/// </summary>
public sealed class HubSpotClientOptions
{
    /// <summary>
    /// The default production HubSpot API base URL.
    /// </summary>
    public const string DefaultBaseUrl = "https://api.hubapi.com";

    /// <summary>
    /// Gets or sets the base URL for HubSpot API requests.
    /// Defaults to <see cref="DefaultBaseUrl"/>.
    /// </summary>
    public Uri BaseUrl { get; set; } = new(DefaultBaseUrl);

    /// <summary>
    /// Gets or sets the HubSpot Private App or OAuth bearer access token.
    /// When omitted, requests are sent anonymously (useful against the local HubSpot Simulator).
    /// </summary>
    public string? AccessToken { get; set; }

    /// <summary>
    /// Gets or sets the relative path probed by <see cref="HubSpotHealthCheck"/>.
    /// Defaults to <c>/crm/v3/objects/contacts?limit=1</c>, which works against both
    /// production HubSpot and the HubSpot Simulator.
    /// </summary>
    public string HealthCheckPath { get; set; } = "/crm/v3/objects/contacts?limit=1";

    /// <summary>
    /// Parses and applies a HubSpot connection string.
    /// Supports either a bare URI (e.g. <c>http://localhost:5000</c>) or semicolon-delimited
    /// key/value pairs (e.g. <c>Endpoint=http://localhost:5000;AccessToken=pat-na1-...</c>).
    /// </summary>
    /// <param name="connectionString">The connection string to parse.</param>
    public void ApplyConnectionString(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        var trimmed = connectionString.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var directUri) &&
            (directUri.Scheme == Uri.UriSchemeHttp || directUri.Scheme == Uri.UriSchemeHttps))
        {
            BaseUrl = directUri;
            AccessToken = null;
            return;
        }

        Uri? parsedBaseUrl = null;
        string? parsedAccessToken = null;

        foreach (var segment in trimmed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equalsIndex = segment.IndexOf('=', StringComparison.Ordinal);
            if (equalsIndex <= 0)
            {
                continue;
            }

            var key = segment[..equalsIndex].Trim();
            var value = segment[(equalsIndex + 1)..].Trim();

            if (key.Equals("Endpoint", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("BaseUrl", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Url", StringComparison.OrdinalIgnoreCase))
            {
                if (!Uri.TryCreate(value, UriKind.Absolute, out var parsedUri))
                {
                    throw new FormatException($"Invalid HubSpot connection string {key} URI: '{value}'.");
                }

                parsedBaseUrl = parsedUri;
            }
            else if (key.Equals("AccessToken", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("Token", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("ApiKey", StringComparison.OrdinalIgnoreCase))
            {
                parsedAccessToken = value;
            }
        }

        if (parsedBaseUrl is not null)
        {
            BaseUrl = parsedBaseUrl;
            AccessToken = parsedAccessToken;
        }
        else if (parsedAccessToken is not null)
        {
            AccessToken = parsedAccessToken;
        }
    }
}
