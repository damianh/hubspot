using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace DamianH.HubSpot.MockServer.Policies;

internal sealed class SimulatorPolicyMiddleware(
    RequestDelegate next,
    TokenBucketRateLimiter rateLimiter,
    FaultInjectionStore faultStore)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;

        // Bypass policies for control plane, simulator UI, static assets, and Blazor framework files
        if (IsExemptPath(path))
        {
            await next(context);
            return;
        }

        // 1. Rate limiting
        var decision = rateLimiter.TryAcquire();
        if (rateLimiter.GetConfig().Enabled)
        {
            context.Response.Headers["X-HubSpot-RateLimit-Max"] = decision.BurstMax.ToString(CultureInfo.InvariantCulture);
            context.Response.Headers["X-HubSpot-RateLimit-Remaining"] = decision.BurstRemaining.ToString(CultureInfo.InvariantCulture);
            context.Response.Headers["X-HubSpot-RateLimit-Interval-Milliseconds"] = decision.BurstIntervalMs.ToString(CultureInfo.InvariantCulture);
            context.Response.Headers["X-HubSpot-RateLimit-Daily"] = decision.DailyMax.ToString(CultureInfo.InvariantCulture);
            context.Response.Headers["X-HubSpot-RateLimit-Daily-Remaining"] = decision.DailyRemaining.ToString(CultureInfo.InvariantCulture);

            if (!decision.Allowed)
            {
                context.Response.Headers["Retry-After"] = decision.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(new
                {
                    status = "error",
                    message = $"You have reached your {decision.PolicyName} limit.",
                    correlationId = Guid.NewGuid().ToString(),
                    policyName = decision.PolicyName,
                    category = "RATE_LIMIT"
                }));
                return;
            }
        }

        // 2. Fault injection
        var fault = faultStore.MatchAndConsume(context.Request.Method, path);
        if (fault is not null)
        {
            if (fault.LatencyMs > 0)
            {
                await Task.Delay(fault.LatencyMs, context.RequestAborted);
            }

            if (fault.StatusCode is >= 400)
            {
                context.Response.StatusCode = fault.StatusCode.Value;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(new
                {
                    status = "error",
                    message = fault.ErrorMessage ?? "Injected simulator fault",
                    correlationId = Guid.NewGuid().ToString(),
                    category = fault.ErrorCategory ?? "INTERNAL_ERROR"
                }));
                return;
            }
        }

        await next(context);
    }

    private static bool IsExemptPath(string path) =>
        path.StartsWith("/_sim", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/_framework", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/_content", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/ui", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/sim/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/objects", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/lists", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/help-desk", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/automation/workflows", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/apps/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/settings/objects", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/settings/apps", StringComparison.OrdinalIgnoreCase) ||
        path == "/settings" ||
        path == "/" ||
        path == "/index.html" ||
        path == "/favicon.ico";
}
