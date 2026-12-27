using System.Globalization;
using DamianH.HubSpot.MockServer.Apis.Models;
using DamianH.HubSpot.MockServer.Repositories.DealSplit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DamianH.HubSpot.MockServer.Routes;

internal static partial class ApiRoutes
{
    internal static void RegisterDealSplitBatches(WebApplication app)
    {
        RegisterDealSplitBatch(app, "/crm/objects/v3/deals/splits");
        RegisterDealSplitBatch(app, "/deal-splits/2026-03");
        RegisterDealSplitBatch(app, "/deal-splits/2026-09");
    }

    private static void RegisterDealSplitBatch(WebApplication app, string prefix)
    {
        var batch = app.MapGroup($"{prefix}/batch").WithTags("Deal Splits");
        batch.MapPost("/read", ReadDealSplits);
        batch.MapPost("/upsert", UpsertDealSplits);
    }

    private static IResult ReadDealSplits(
        BatchInputSimplePublicObjectId request,
        DealSplitRepository repo,
        TimeProvider timeProvider)
    {
        var startedAt = timeProvider.GetUtcNow();
        var results = request.Inputs
            .Select(input => new DealToSplits(input.Id, repo.Read(input.Id)))
            .ToArray();
        return DealSplitBatchResponse(results, startedAt, timeProvider.GetUtcNow());
    }

    private static IResult UpsertDealSplits(
        BatchDealSplitRequest request,
        DealSplitRepository repo,
        TimeProvider timeProvider)
    {
        if (request.Inputs.Any(input =>
            input.Splits.Any(split => split.Percentage < 0 || decimal.Round(split.Percentage, 8) != split.Percentage) ||
            input.Splits.Sum(split => split.Percentage) != 1))
        {
            return Results.BadRequest("Split percentages must be nonnegative, have at most eight decimal places, and sum to 1 per deal.");
        }

        var startedAt = timeProvider.GetUtcNow();
        var results = request.Inputs.Select(input =>
        {
            var id = input.Id.ToString(CultureInfo.InvariantCulture);
            return new DealToSplits(id, repo.Replace(id, input.Splits));
        }).ToArray();
        return DealSplitBatchResponse(results, startedAt, timeProvider.GetUtcNow());
    }

    private static IResult DealSplitBatchResponse(DealToSplits[] results, DateTimeOffset startedAt, DateTimeOffset completedAt) =>
        Results.Ok(new { status = "COMPLETE", startedAt, completedAt, results });

    internal sealed record DealToSplits(string Id, SimplePublicObject[] Splits);

    internal sealed record BatchDealSplitRequest
    {
        public required DealSplitRequest[] Inputs { get; init; }
    }

    internal sealed record DealSplitRequest
    {
        public required long Id { get; init; }
        public required DealSplitInput[] Splits { get; init; }
    }
}
