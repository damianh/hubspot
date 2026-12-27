using DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Dependency injection registration extensions for HubSpot Kiota clients.
/// </summary>
public static class HubSpotServiceCollectionExtensions
{
    private const string DefaultOptionsName = "__default";
    private const string HttpClientPrefix = "HubSpot.KiotaClient:";

    /// <summary>
    /// Registers HubSpot Kiota infrastructure (<see cref="IRequestAdapter"/> and <see cref="IHubSpotClientFactory"/>)
    /// bound from configuration (<c>HubSpot</c> section and <c>ConnectionStrings:{connectionName}</c>).
    /// </summary>
    public static IServiceCollection AddHubSpotClient(
        this IServiceCollection services,
        IConfiguration configuration,
        string connectionName = "hubspot",
        Action<HubSpotClientOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionName);

        return RegisterClient(
            services,
            serviceKey: null,
            options =>
            {
                BindConfiguration(configuration, connectionName, options);
                configure?.Invoke(options);
            });
    }

    /// <summary>
    /// Registers HubSpot Kiota infrastructure (<see cref="IRequestAdapter"/> and <see cref="IHubSpotClientFactory"/>)
    /// using an explicit options configuration callback.
    /// </summary>
    public static IServiceCollection AddHubSpotClient(
        this IServiceCollection services,
        Action<HubSpotClientOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        return RegisterClient(services, serviceKey: null, configure);
    }

    /// <summary>
    /// Registers keyed HubSpot Kiota infrastructure (<see cref="IRequestAdapter"/> and <see cref="IHubSpotClientFactory"/>)
    /// for multi-portal scenarios, bound from configuration.
    /// </summary>
    public static IServiceCollection AddKeyedHubSpotClient(
        this IServiceCollection services,
        string serviceKey,
        IConfiguration configuration,
        string? connectionName = null,
        Action<HubSpotClientOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceKey);
        ArgumentNullException.ThrowIfNull(configuration);

        var effectiveConnectionName = string.IsNullOrWhiteSpace(connectionName) ? serviceKey : connectionName;

        return RegisterClient(
            services,
            serviceKey,
            options =>
            {
                BindConfiguration(configuration, effectiveConnectionName, options);
                configure?.Invoke(options);
            });
    }

    /// <summary>
    /// Registers keyed HubSpot Kiota infrastructure (<see cref="IRequestAdapter"/> and <see cref="IHubSpotClientFactory"/>)
    /// for multi-portal scenarios using an explicit options callback.
    /// </summary>
    public static IServiceCollection AddKeyedHubSpotClient(
        this IServiceCollection services,
        string serviceKey,
        Action<HubSpotClientOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceKey);
        ArgumentNullException.ThrowIfNull(configure);

        return RegisterClient(services, serviceKey, configure);
    }

    /// <summary>
    /// Registers a specific generated HubSpot Kiota API client (for example <c>HubSpotCRMContactsV3Client</c>)
    /// backed by the default <see cref="IHubSpotClientFactory"/>.
    /// </summary>
    public static IServiceCollection AddHubSpotApiClient<TClient>(this IServiceCollection services)
        where TClient : BaseRequestBuilder
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddTransient(sp => sp.GetRequiredService<IHubSpotClientFactory>().Create<TClient>());
        return services;
    }

    /// <summary>
    /// Registers a keyed generated HubSpot Kiota API client backed by the keyed <see cref="IHubSpotClientFactory"/>.
    /// </summary>
    public static IServiceCollection AddKeyedHubSpotApiClient<TClient>(
        this IServiceCollection services,
        string serviceKey)
        where TClient : BaseRequestBuilder
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceKey);

        services.TryAddKeyedTransient(
            serviceKey,
            (sp, key) => sp.GetRequiredKeyedService<IHubSpotClientFactory>(key).Create<TClient>());
        return services;
    }

    /// <summary>
    /// Adds a health check verifying connectivity to the configured HubSpot API or Simulator endpoint.
    /// </summary>
    public static IHealthChecksBuilder AddHubSpotHealthCheck(
        this IHealthChecksBuilder builder,
        string? name = null,
        string? serviceKey = null,
        HealthStatus? failureStatus = null,
        IEnumerable<string>? tags = null,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var optionsName = serviceKey ?? DefaultOptionsName;
        var httpClientName = GetHttpClientName(optionsName);
        var checkName = name ?? (serviceKey is null ? "hubspot" : $"hubspot-{serviceKey}");

        return builder.Add(new HealthCheckRegistration(
            checkName,
            sp =>
            {
                var optionsMonitor = sp.GetRequiredService<IOptionsMonitor<HubSpotClientOptions>>();
                var options = optionsMonitor.Get(optionsName);
                var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
                return new HubSpotHealthCheck(httpClientFactory, httpClientName, options);
            },
            failureStatus,
            tags,
            timeout));
    }

    private static IServiceCollection RegisterClient(
        IServiceCollection services,
        string? serviceKey,
        Action<HubSpotClientOptions> configure)
    {
        var optionsName = serviceKey ?? DefaultOptionsName;
        var httpClientName = GetHttpClientName(optionsName);

        services.AddOptions<HubSpotClientOptions>(optionsName).Configure(configure);

        services.AddHttpClient(httpClientName, (sp, client) =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<HubSpotClientOptions>>().Get(optionsName);
            client.BaseAddress = options.BaseUrl;
        });

        if (serviceKey is null)
        {
            services.TryAddTransient<IRequestAdapter>(sp => CreateRequestAdapter(sp, optionsName, httpClientName));
            services.TryAddTransient<IHubSpotClientFactory>(sp =>
                new HubSpotClientFactory(sp.GetRequiredService<IRequestAdapter>()));
        }
        else
        {
            services.TryAddKeyedTransient<IRequestAdapter>(
                serviceKey,
                (sp, _) => CreateRequestAdapter(sp, optionsName, httpClientName));

            services.TryAddKeyedTransient<IHubSpotClientFactory>(
                serviceKey,
                (sp, key) => new HubSpotClientFactory(sp.GetRequiredKeyedService<IRequestAdapter>(key)));
        }

        return services;
    }

    private static HttpClientRequestAdapter CreateRequestAdapter(
        IServiceProvider serviceProvider,
        string optionsName,
        string httpClientName)
    {
        var options = serviceProvider.GetRequiredService<IOptionsMonitor<HubSpotClientOptions>>().Get(optionsName);
        var httpClient = serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient(httpClientName);

        IAuthenticationProvider authProvider = string.IsNullOrWhiteSpace(options.AccessToken)
            ? new AnonymousAuthenticationProvider()
            : new BaseBearerTokenAuthenticationProvider(new StaticBearerAccessTokenProvider(options.AccessToken, options.BaseUrl.Host));

        var adapter = new HttpClientRequestAdapter(authProvider, httpClient: httpClient)
        {
            BaseUrl = options.BaseUrl.ToString().TrimEnd('/')
        };

        return adapter;
    }

    private static void BindConfiguration(
        IConfiguration configuration,
        string connectionName,
        HubSpotClientOptions options)
    {
        configuration.GetSection("HubSpot").Bind(options);

        if (!connectionName.Equals("hubspot", StringComparison.OrdinalIgnoreCase))
        {
            configuration.GetSection($"HubSpot:{connectionName}").Bind(options);
        }

        var connectionString = configuration.GetConnectionString(connectionName);
        options.ApplyConnectionString(connectionString);
    }

    private static string GetHttpClientName(string optionsName) => $"{HttpClientPrefix}{optionsName}";
}
