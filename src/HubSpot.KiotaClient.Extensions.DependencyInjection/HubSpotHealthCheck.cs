using System.Net.Http.Headers;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection;

/// <summary>
/// Health check that verifies connectivity to a configured HubSpot API endpoint or Simulator.
/// </summary>
public sealed class HubSpotHealthCheck(
    IHttpClientFactory httpClientFactory,
    string httpClientName,
    HubSpotClientOptions options) : IHealthCheck
{
    private readonly IHttpClientFactory _httpClientFactory =
        httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));

    private readonly string _httpClientName =
        httpClientName ?? throw new ArgumentNullException(nameof(httpClientName));

    private readonly HubSpotClientOptions _options =
        options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var baseUri = _options.BaseUrl;
            if (string.IsNullOrWhiteSpace(_options.HealthCheckPath) ||
                !Uri.TryCreate(baseUri, _options.HealthCheckPath, out var targetUri) ||
                !IsSameOrigin(baseUri, targetUri))
            {
                return HealthCheckResult.Unhealthy(
                    $"HubSpot health check path '{_options.HealthCheckPath}' resolves outside BaseUrl origin '{baseUri.GetLeftPart(UriPartial.Authority)}'.");
            }

            using var client = _httpClientFactory.CreateClient(_httpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, targetUri);

            if (!string.IsNullOrWhiteSpace(_options.AccessToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AccessToken);
            }

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return HealthCheckResult.Healthy($"HubSpot endpoint '{_options.BaseUrl}' responded with {(int)response.StatusCode}.");
            }

            return HealthCheckResult.Unhealthy(
                $"HubSpot endpoint '{_options.BaseUrl}' returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy(
                $"Failed to reach HubSpot endpoint '{_options.BaseUrl}': {ex.Message}",
                ex);
        }
    }

    private static bool IsSameOrigin(Uri expected, Uri actual) =>
        expected.IsAbsoluteUri &&
        actual.IsAbsoluteUri &&
        string.Equals(expected.Scheme, actual.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(expected.IdnHost, actual.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        expected.Port == actual.Port &&
        string.IsNullOrEmpty(actual.UserInfo);
}
