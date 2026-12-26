using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DamianH.HubSpot.MockServer.Routes;

internal static partial class ApiRoutes
{
    internal static void RegisterV202609RouteAliases(WebApplication app)
    {
        var aliases = new (PathString VersionedPath, PathString ExistingPath)[]
        {
            ("/account-info/2026-09", "/account-info/v3"),
            ("/app-webhooks/2026-09", "/webhooks/v3"),
            ("/automation/actions/callbacks/2026-09", "/automation/v4/actions/callbacks"),
            ("/automation/actions/2026-09", "/automation/v4/actions"),
            ("/automation/sequences/2026-09", "/automation/v4/sequences"),
            ("/business-units/public/2026-09/business-units", "/business-units/v3/business-units"),
            ("/cms/audit-logs/2026-09", "/cms/v3/audit-logs"),
            ("/cms/blog-settings/2026-09", "/cms/v3/blog-settings"),
            ("/cms/blogs/2026-09", "/cms/v3/blogs"),
            ("/cms/domains/2026-09", "/cms/v3/domains"),
            ("/cms/hubdb/2026-09", "/cms/v3/hubdb"),
            ("/cms/pages/2026-09", "/cms/v3/pages"),
            ("/cms/site-search/2026-09", "/cms/v3/site-search"),
            ("/cms/source-code/2026-09", "/cms/v3/source-code"),
            ("/cms/url-redirects/2026-09", "/cms/v3/url-redirects"),
            ("/communication-preferences/2026-09", "/communication-preferences/v4"),
            ("/conversations/conversations/2026-09", "/conversations/v3/conversations"),
            ("/conversations/custom-channels/2026-09", "/conversations/v3/custom-channels"),
            ("/crm/exports/2026-09", "/crm/v3/exports"),
            ("/crm/extensions/calling/2026-09", "/crm/v3/extensions/calling"),
            ("/crm/extensions/cards-dev/2026-09", "/crm/v3/extensions/cards"),
            ("/crm/imports/2026-09", "/crm/v3/imports"),
            ("/crm/lists/2026-09", "/crm/v3/lists"),
            ("/crm/object-library/2026-09", "/crm/v4/object-library"),
            ("/crm/owners/2026-09", "/crm/v3/owners"),
            ("/crm/pipelines/2026-09", "/crm/v3/pipelines"),
            ("/crm/properties/2026-09", "/crm/v3/properties"),
            ("/crm-object-schemas/2026-09/schemas", "/crm-object-schemas/v3/schemas"),
            ("/events/2026-09", "/events/v3"),
            ("/feature-flags/2026-09", "/crm/v3/apps/features"),
            ("/files/2026-09", "/files/v3"),
            ("/integrators/timeline/2026-09", "/crm/v3/timeline"),
            ("/marketing/campaigns/2026-09", "/marketing/v3/campaigns"),
            ("/marketing/email-campaigns/2026-09", "/marketing/email-campaigns/2026-03"),
            ("/marketing/emails/2026-09", "/marketing/v3/emails"),
            ("/marketing/marketing-events/2026-09/events", "/marketing/v3/marketing-events/events"),
            ("/marketing/transactional/2026-09", "/marketing/v3/transactional"),
            ("/media-bridge/2026-09", "/cms/v3/media-bridge"),
            ("/meta/network-origins/2026-09", "/meta/network-origins/2025-09"),
            ("/scheduler/2026-09", "/scheduler/v3"),
            ("/settings/currencies/2026-09", "/settings/v3/currencies"),
            ("/settings/teams/2026-09", "/settings/v3/users/teams"),
            ("/settings/users/2026-09", "/settings/v3/users"),
            ("/tax-rates/2026-09/tax-rates", "/tax-rates/v1/tax-rates"),
            ("/url-mappings/2026-09/url-mappings", "/url-mappings/v3/url-mappings"),
            ("/visitor-identification/2026-09", "/conversations/v3/visitor-identification")
        };

        app.Use(async (context, next) =>
        {
            var associationPath = new PathString("/crm/associations/2026-09");
            if (context.Request.Path.StartsWithSegments(associationPath, out var associationSuffix))
            {
                var suffix = (associationSuffix.Value ?? string.Empty).TrimEnd('/');
                var isBatchOperation = suffix.EndsWith("/batch/read", StringComparison.OrdinalIgnoreCase) ||
                                       suffix.EndsWith("/batch/create", StringComparison.OrdinalIgnoreCase) ||
                                       suffix.EndsWith("/batch/archive", StringComparison.OrdinalIgnoreCase);
                var isLabelWrite = (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsPut(context.Request.Method)) &&
                                   suffix.EndsWith("/labels", StringComparison.OrdinalIgnoreCase);
                if (!isLabelWrite)
                {
                    var target = isBatchOperation
                        ? new PathString("/crm/associations/2025-09")
                        : new PathString("/crm/v4/associations");
                    context.Request.Path = target.Add(associationSuffix);
                }
            }
            else
            {
                foreach (var (versionedPath, existingPath) in aliases)
                {
                    if (context.Request.Path.StartsWithSegments(versionedPath, out var remainingPath))
                    {
                        context.Request.Path = existingPath.Add(remainingPath);
                        break;
                    }
                }
            }

            await next();
        });
        app.UseRouting();
    }
}
