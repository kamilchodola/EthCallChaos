using EthCallChaos.Database;

namespace EthCallChaos.Api;

public static class LeaderboardEndpoints
{
    public static void MapLeaderboardEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/leaderboard");

        group.MapGet("/", (DbReader db, int top = 25, string sortBy = "mean_ms") =>
        {
            var entries = db.GetLeaderboard(top, sortBy);
            return Results.Ok(entries.Select(e => new
            {
                e.TestCaseId,
                e.RankPosition,
                e.MeanMs,
                e.MedianMs,
                e.P99Ms,
                e.StdDevMs,
                e.ToAddress,
                e.CalldataPreview,
                e.GasLimit,
                e.GenerationNumber,
                e.FirstSeenAt,
                e.LastValidatedAt,
                e.TimesValidated
            }));
        });

        group.MapGet("/{testCaseId:long}", (DbReader db, long testCaseId) =>
        {
            var entry = db.GetLeaderboardEntry(testCaseId);
            if (entry is null) return Results.NotFound();

            var population = db.GetPopulationForGeneration(0);
            var testCase = db.GetTopFitness(10000)
                .FirstOrDefault(tc => tc.Id == testCaseId);

            if (testCase is null)
            {
                return Results.Ok(new
                {
                    entry.TestCaseId,
                    ToAddress = entry.ToAddress,
                    Calldata = entry.CalldataPreview,
                    entry.GasLimit,
                    entry.MeanMs,
                    entry.MedianMs,
                    entry.P99Ms,
                    entry.StdDevMs,
                    entry.GenerationNumber,
                    entry.TimesValidated
                });
            }

            return Results.Ok(new
            {
                entry.TestCaseId,
                testCase.ToAddress,
                testCase.Calldata,
                testCase.GasLimit,
                testCase.Value,
                testCase.BlockNumber,
                testCase.FromAddress,
                testCase.UseMulticall,
                entry.MeanMs,
                entry.MedianMs,
                entry.P99Ms,
                entry.StdDevMs,
                entry.GenerationNumber,
                testCase.Origin,
                testCase.ParentId1,
                testCase.ParentId2,
                entry.TimesValidated
            });
        });
    }
}
