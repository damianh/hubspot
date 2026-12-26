namespace Aspire.Hosting.ApplicationModel;

/// <summary>
/// Common contract for HubSpot Simulator resources hosted in .NET Aspire
/// (both container and in-process modes).
/// </summary>
public interface IHubSpotSimulatorResource
    : IResourceWithConnectionString,
      IResourceWithEndpoints,
      IResourceWithWaitSupport
{
    /// <summary>
    /// Gets the primary HTTP endpoint for the HubSpot Simulator.
    /// </summary>
    EndpointReference PrimaryEndpoint { get; }
}
