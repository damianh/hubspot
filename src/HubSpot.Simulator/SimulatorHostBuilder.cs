using DamianH.HubSpot.MockServer;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.Simulator;

public static class SimulatorHostBuilder
{
    public static WebApplication BuildSimulatorApp(
        string[] args,
        Action<HubSpotSimulatorOptions>? configureOverrides = null,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        var parsed = ParseArguments(args);
        var builder = WebApplication.CreateBuilder(args);

        if (parsed.Port.HasValue)
        {
            builder.WebHost.UseUrls($"http://127.0.0.1:{parsed.Port.Value}");
        }
        else if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")) &&
                 string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("URLS")))
        {
            builder.WebHost.UseUrls("http://0.0.0.0:8080");
        }

        configureBuilder?.Invoke(builder);

        builder.Services.AddHubSpotSimulator(options =>
        {
            options.SeedPreset = parsed.SeedPreset ?? "saas-crm";
            options.SeedFilePath = parsed.SnapshotPath;
            options.StrictValidation = parsed.StrictValidation ?? true;
            options.EnableRateLimiting = parsed.EnableRateLimiting ?? false;
            options.ExtensionsDirectory = parsed.ExtensionsDirectory;
            if (parsed.PortalId.HasValue)
            {
                options.PortalId = parsed.PortalId.Value;
            }

            configureOverrides?.Invoke(options);
        });

        var app = builder.Build();

        if (app.Environment.IsDevelopment())
        {
            app.UseWebAssemblyDebugging();
        }

        app.UseBlazorFrameworkFiles();
        app.UseStaticFiles();
        app.MapHubSpotSimulator();
        app.MapFallbackToFile("index.html");

        return app;
    }

    internal static ParsedSimArgs ParseArguments(string[] args)
    {
        var port = ParseIntEnv("HUBSPOT_SIM_PORT");
        var seed = Environment.GetEnvironmentVariable("HUBSPOT_SIM_SEED");
        var snapshot = Environment.GetEnvironmentVariable("HUBSPOT_SIM_SNAPSHOT");
        var strict = ParseBoolEnv("HUBSPOT_SIM_STRICT_VALIDATION");
        var rateLimit = ParseBoolEnv("HUBSPOT_SIM_RATE_LIMIT");
        var extensions = Environment.GetEnvironmentVariable("HUBSPOT_SIM_EXTENSIONS");
        var portalId = ParseLongEnv("HUBSPOT_SIM_PORTAL_ID");

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string? NextVal() => i + 1 < args.Length ? args[++i] : null;

            switch (arg)
            {
                case "--port" when int.TryParse(NextVal(), out var p):
                    port = p;
                    break;
                case "--seed":
                    seed = NextVal();
                    break;
                case "--snapshot":
                    snapshot = NextVal();
                    break;
                case "--strict-validation" when bool.TryParse(NextVal(), out var s):
                    strict = s;
                    break;
                case "--rate-limit":
                    if (i + 1 < args.Length && bool.TryParse(args[i + 1], out var rl))
                    {
                        rateLimit = rl;
                        i++;
                    }
                    else
                    {
                        rateLimit = true;
                    }
                    break;
                case "--extensions":
                    extensions = NextVal();
                    break;
                case "--portal-id" when long.TryParse(NextVal(), out var pid):
                    portalId = pid;
                    break;
            }
        }

        return new ParsedSimArgs(port, seed, snapshot, strict, rateLimit, extensions, portalId);
    }

    private static int? ParseIntEnv(string key) =>
        int.TryParse(Environment.GetEnvironmentVariable(key), out var v) ? v : null;

    private static long? ParseLongEnv(string key) =>
        long.TryParse(Environment.GetEnvironmentVariable(key), out var v) ? v : null;

    private static bool? ParseBoolEnv(string key) =>
        bool.TryParse(Environment.GetEnvironmentVariable(key), out var v) ? v : null;

    internal sealed record ParsedSimArgs(
        int? Port,
        string? SeedPreset,
        string? SnapshotPath,
        bool? StrictValidation,
        bool? EnableRateLimiting,
        string? ExtensionsDirectory,
        long? PortalId);
}
