using Microsoft.Kiota.Abstractions;

namespace DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection;

/// <summary>
/// Factory for instantiating any generated HubSpot Kiota API client
/// (for example <c>HubSpotCRMContactsV3Client</c>) backed by a configured <see cref="IRequestAdapter"/>.
/// </summary>
public interface IHubSpotClientFactory
{
    /// <summary>
    /// Gets the underlying Kiota <see cref="IRequestAdapter"/> used by clients created from this factory.
    /// </summary>
    IRequestAdapter RequestAdapter { get; }

    /// <summary>
    /// Creates an instance of the specified HubSpot Kiota API client type.
    /// </summary>
    /// <typeparam name="TClient">The generated Kiota client type inheriting from <see cref="BaseRequestBuilder"/>.</typeparam>
    /// <returns>A new <typeparamref name="TClient"/> configured with <see cref="RequestAdapter"/>.</returns>
    TClient Create<TClient>() where TClient : BaseRequestBuilder;
}
