using DamianH.HubSpot.MockServer.Repositories.CrmCard;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DamianH.HubSpot.MockServer.Extensions;

internal static class ExtensionRoutes
{
    public static void MapExtensions(WebApplication app)
    {
        var group = app.MapGroup("/_sim/extensions").WithTags("Simulator UI Extensions");

        group.MapGet("", (
            [FromQuery] string? location,
            [FromQuery] string? objectTypeId,
            UiExtensionRegistry registry,
            CrmCardRepository crmCards) =>
        {
            return Results.Ok(new
            {
                apps = SanitizeApps(registry.ListApps()),
                extensions = registry.ListExtensions(location, objectTypeId).Select(e => new
                {
                    e.AppId,
                    e.Uid,
                    e.Name,
                    e.Description,
                    e.Location,
                    e.ObjectTypes,
                    e.IsBuiltIn,
                    permittedIframeUrls = registry.GetApp(e.AppId)?.PermittedIframeUrls ?? [],
                    bundleUrl = $"/_sim/extensions/bundle/{Uri.EscapeDataString(e.AppId)}/{Uri.EscapeDataString(e.Uid)}"
                }),
                legacyCardCount = crmCards.GetAllCardsByApp().Values.Sum(c => c.Count)
            });
        });

        group.MapPost("", ([FromBody] RegisterExtensionRequest req, UiExtensionRegistry registry) =>
        {
            if (req.Extension is not null && !string.IsNullOrWhiteSpace(req.Extension.EntrypointFilePath))
            {
                return Results.BadRequest(new
                {
                    status = "error",
                    message = "entrypointFilePath cannot be supplied via HTTP registration; use inlineScript or configure ExtensionsDirectory."
                });
            }

            if (req.Extensions is not null && req.Extensions.Any(e => !string.IsNullOrWhiteSpace(e.EntrypointFilePath)))
            {
                return Results.BadRequest(new
                {
                    status = "error",
                    message = "entrypointFilePath cannot be supplied via HTTP registration; use inlineScript or configure ExtensionsDirectory."
                });
            }

            if (req.App is not null)
            {
                registry.RegisterApp(req.App);
            }

            if (req.Extension is not null)
            {
                registry.RegisterExtension(req.Extension);
            }

            if (req.Extensions is not null)
            {
                foreach (var ext in req.Extensions)
                {
                    registry.RegisterExtension(ext);
                }
            }

            return Results.Created("/_sim/extensions", new
            {
                apps = SanitizeApps(registry.ListApps()),
                extensions = registry.ListExtensions()
            });
        });

        group.MapPost("/load-directory", ([FromBody] LoadDirectoryRequest req, UiExtensionRegistry registry) =>
        {
            if (string.IsNullOrWhiteSpace(req.Path) ||
                !registry.TryResolveDirectoryWithinConfiguredExtensionsDirectory(req.Path, out var resolvedDirectoryPath))
            {
                return Results.BadRequest(new
                {
                    status = "error",
                    message = "Directory path must be within the configured ExtensionsDirectory."
                });
            }

            if (!Directory.Exists(resolvedDirectoryPath))
            {
                return Results.BadRequest(new { status = "error", message = "Directory path does not exist." });
            }

            var loaded = registry.LoadFromDirectory(resolvedDirectoryPath);
            return Results.Ok(new { loaded, apps = SanitizeApps(registry.ListApps()), extensions = registry.ListExtensions() });
        });

        group.MapDelete("/{appId}", (string appId, UiExtensionRegistry registry) =>
            registry.RemoveApp(appId) ? Results.NoContent() : Results.NotFound());

        group.MapGet("/bundle/{appId}/{uid}", (string appId, string uid, UiExtensionRegistry registry) =>
        {
            var source = registry.GetExtensionSource(appId, uid);
            return source is null
                ? Results.NotFound(new { status = "error", message = $"Extension '{appId}/{uid}' not found." })
                : Results.Content(source, "application/javascript; charset=utf-8");
        });

        group.MapPost("/proxy", async (
            [FromBody] ExtensionProxyRequest req,
            HttpContext httpContext,
            ExtensionFetchProxy proxy,
            CancellationToken ct) =>
        {
            var resp = await proxy.ExecuteFetchAsync(req, ct);
            if (!string.IsNullOrWhiteSpace(resp.ErrorSource))
            {
                httpContext.Response.Headers["X-HubSpot-Fetch-Error-Source"] = resp.ErrorSource;
            }

            return Results.Json(resp, statusCode: resp.ErrorSource == "proxy" ? resp.Status : StatusCodes.Status200OK);
        });

        group.MapGet("/legacy-cards", async (
            [FromQuery] string objectTypeId,
            [FromQuery] string objectId,
            ExtensionFetchProxy proxy,
            CancellationToken ct) =>
        {
            var cards = await proxy.FetchLegacyCardsForRecordAsync(objectTypeId, objectId, ct);
            return Results.Ok(new { results = cards });
        });

        group.MapGet("/logs", ([FromQuery] int? limit, UiExtensionRegistry registry) =>
            Results.Ok(new { results = registry.GetLogs(limit ?? 100) }));

        group.MapPost("/logs", ([FromBody] ExtensionClientLogRequest req, UiExtensionRegistry registry, TimeProvider clock) =>
        {
            registry.AddLog(new ExtensionLogEntry
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Timestamp = clock.GetUtcNow(),
                AppId = req.AppId,
                ExtensionUid = req.ExtensionUid,
                Kind = "log",
                Level = string.IsNullOrWhiteSpace(req.Level) ? "info" : req.Level,
                Message = req.Message
            });
            return Results.Accepted();
        });

        group.MapDelete("/logs", (UiExtensionRegistry registry) =>
        {
            registry.ClearLogs();
            return Results.NoContent();
        });
    }

    private static List<SanitizedUiExtensionApp> SanitizeApps(IReadOnlyList<UiExtensionApp> apps) =>
        apps.Select(a => new SanitizedUiExtensionApp(
            a.AppId,
            a.Uid,
            a.Name,
            a.PermittedFetchUrls,
            a.PermittedIframeUrls,
            a.AllowLocalhostFetch,
            a.IsBuiltIn)).ToList();

    internal sealed record SanitizedUiExtensionApp(
        string AppId,
        string Uid,
        string Name,
        List<string> PermittedFetchUrls,
        List<string> PermittedIframeUrls,
        bool AllowLocalhostFetch,
        bool IsBuiltIn);

    internal sealed record RegisterExtensionRequest(
        UiExtensionApp? App,
        UiExtensionDefinition? Extension,
        List<UiExtensionDefinition>? Extensions);

    internal sealed record LoadDirectoryRequest(string Path);

    internal sealed record ExtensionClientLogRequest(
        string AppId,
        string? ExtensionUid,
        string Level,
        string Message);
}
