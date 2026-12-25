using Microsoft.Kiota.Abstractions.Authentication;

namespace DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection;

/// <summary>
/// A Kiota <see cref="IAccessTokenProvider"/> that supplies a static HubSpot bearer token
/// (such as a Private App access token).
/// </summary>
public sealed class StaticBearerAccessTokenProvider : IAccessTokenProvider
{
    private readonly string _accessToken;

    /// <summary>
    /// Initializes a new instance of <see cref="StaticBearerAccessTokenProvider"/>.
    /// </summary>
    /// <param name="accessToken">The bearer token value (without the <c>Bearer </c> prefix).</param>
    /// <param name="allowedHosts">Optional allowed hosts. When empty, all hosts are permitted.</param>
    public StaticBearerAccessTokenProvider(string accessToken, params string[] allowedHosts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        _accessToken = accessToken;
        AllowedHostsValidator = new AllowedHostsValidator(allowedHosts);
    }

    /// <inheritdoc />
    public AllowedHostsValidator AllowedHostsValidator { get; }

    /// <inheritdoc />
    public Task<string> GetAuthorizationTokenAsync(
        Uri uri,
        Dictionary<string, object>? additionalAuthenticationContext = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!AllowedHostsValidator.IsUrlHostValid(uri))
        {
            return Task.FromResult(string.Empty);
        }

        return Task.FromResult(_accessToken);
    }
}
