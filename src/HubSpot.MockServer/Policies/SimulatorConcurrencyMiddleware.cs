using DamianH.HubSpot.MockServer.Core;
using Microsoft.AspNetCore.Http;

namespace DamianH.HubSpot.MockServer.Policies;

internal sealed class SimulatorConcurrencyMiddleware(
    RequestDelegate next,
    PortalConcurrencyGate gate)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        if (ShouldBypassReadGate(path))
        {
            await next(context);
            return;
        }

        using var _ = await gate.EnterReadAsync(context.RequestAborted);
        await next(context);
    }

    private static bool ShouldBypassReadGate(string path) =>
        // Exclusive portal operations acquire EnterWrite() directly inside PortalState / SeedCatalog
        path.StartsWith("/_sim/snapshot", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/_sim/reset", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/_sim/seed/", StringComparison.OrdinalIgnoreCase) ||
        // Long-lived SSE stream and outbound HTTP operations must not hold the read gate across network I/O
        path.StartsWith("/_sim/events/stream", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/_sim/extensions/proxy", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/_sim/extensions/legacy-cards", StringComparison.OrdinalIgnoreCase) ||
        (path.StartsWith("/_sim/webhooks/deliveries/", StringComparison.OrdinalIgnoreCase) &&
         path.EndsWith("/replay", StringComparison.OrdinalIgnoreCase)) ||
        // Static / Blazor framework assets
        path.StartsWith("/_framework", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/_content", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase) ||
        path == "/index.html" ||
        path == "/favicon.ico";
}
