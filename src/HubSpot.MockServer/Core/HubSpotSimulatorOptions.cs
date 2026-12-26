namespace DamianH.HubSpot.MockServer.Core;

public sealed class HubSpotSimulatorOptions
{
    public bool StrictValidation { get; set; } = true;

    public long PortalId { get; set; } = 12345678;

    public string PortalTimezone { get; set; } = "UTC";

    public string DataHostingLocation { get; set; } = "na1";

    public string WebhookClientSecret { get; set; } = "sim-webhook-secret";

    public int WebhookMaxRetryAttempts { get; set; } = 3;

    public TimeSpan WebhookRetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(100);

    public int MaxCausationDepth { get; set; } = 10;

    public bool EnableRateLimiting { get; set; }

    public int RateLimitBurstMax { get; set; } = 100;

    public int RateLimitBurstIntervalMs { get; set; } = 10_000;

    public int RateLimitDailyMax { get; set; } = 250_000;

    public TimeProvider? TimeProvider { get; set; }

    public string? SeedPreset { get; set; }

    public string? SeedFilePath { get; set; }

    public string? ExtensionsDirectory { get; set; }

    public bool AllowLocalhostExtensionFetch { get; set; } = true;
}
