namespace Aspire.Hosting.ApplicationModel;

/// <summary>
/// A container-backed HubSpot Simulator resource for .NET Aspire, including the
/// full Blazor WebAssembly Simulator UI, CRM/Non-CRM APIs, and control plane.
/// </summary>
public class HubSpotSimulatorResource(string name) : ContainerResource(name), IHubSpotSimulatorResource
{
    internal const string PrimaryEndpointName = "http";
    internal const int ContainerPort = 8080;

    private EndpointReference? _primaryEndpoint;

    /// <inheritdoc />
    public EndpointReference PrimaryEndpoint =>
        _primaryEndpoint ??= new EndpointReference(this, PrimaryEndpointName);

    /// <summary>
    /// Gets the connection string expression (<c>Endpoint=http://...</c>) for the HubSpot Simulator.
    /// </summary>
    public ReferenceExpression ConnectionStringExpression =>
        ReferenceExpression.Create($"Endpoint={PrimaryEndpoint.Property(EndpointProperty.Url)}");
}
