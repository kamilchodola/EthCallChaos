using EthCallChaos.Database;

namespace EthCallChaos.Api;

public static class StatsEndpoints
{
    private static readonly DateTime StartTime = DateTime.UtcNow;

    public static void MapStatsEndpoints(this WebApplication app)
    {
        app.MapGet("/api/stats", (DbReader db) =>
        {
            var stats = db.GetStats();
            return Results.Ok(new
            {
                stats.TotalGenerations,
                stats.TotalTestCases,
                stats.TotalExecutions,
                stats.TotalValidations,
                stats.BestFitnessEver,
                stats.CurrentGenerationNumber,
                UptimeSeconds = (DateTime.UtcNow - StartTime).TotalSeconds,
                stats.LeaderboardSize
            });
        });

        app.MapGet("/api/stats/timeseries", (DbReader db, string metric = "best_per_generation", int hours = 24) =>
        {
            var data = db.GetTimeseries(metric, hours);
            return Results.Ok(data.Select(p => new
            {
                p.Timestamp,
                p.Value
            }));
        });
    }
}
