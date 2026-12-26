using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DamianH.HubSpot.MockServer.Routes;

internal static partial class ApiRoutes
{
    internal static void RegisterCrmObjectsV202603AndV202609(WebApplication app)
    {
        RegisterCrmObjects(app, "/crm/objects/2026-03", "CRM Objects V202603");

        var group = RegisterCrmObjects(app, "/crm/objects/2026-09", "CRM Objects V202609");
        group.MapPost("gdpr-delete", GdprDeleteV202509);
        group.MapGet("{objectId}/associations/{toObjectType}", Associations.ListObjectAssociations);
    }

    private static RouteGroupBuilder RegisterCrmObjects(
        WebApplication app,
        string prefix,
        string tag)
    {
        var group = app.MapGroup($"{prefix}/{{objectType}}").WithTags(tag);
        group.MapGet("", GetObjectsV202509);
        group.MapPost("", CreateObjectV202509);
        group.MapGet("{objectId}", GetObjectByIdV202509);
        group.MapPatch("{objectId}", UpdateObjectV202509);
        group.MapDelete("{objectId}", DeleteObjectV202509);

        group.MapPost("batch/create", BatchCreateV202509);
        group.MapPost("batch/read", BatchReadV202509);
        group.MapPost("batch/update", BatchUpdateV202509);
        group.MapPost("batch/upsert", BatchUpsertV202509);
        group.MapPost("batch/archive", BatchArchiveV202509);

        group.MapPost("search", SearchObjectsV202509);
        group.MapPost("merge", MergeV202509);
        return group;
    }
}
