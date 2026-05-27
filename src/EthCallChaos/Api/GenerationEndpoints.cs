using EthCallChaos.Database;

namespace EthCallChaos.Api;

public static class GenerationEndpoints
{
    public static void MapGenerationEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/generations");

        group.MapGet("/current", (DbReader db, DbWriter dbWriter) =>
        {
            var gen = db.GetCurrentGeneration();
            if (gen is null) return Results.Ok(new { Status = "not_started" });

            var evaluatedCount = 0;
            var metaStr = dbWriter.GetMetadata("total_test_cases");
            if (int.TryParse(metaStr, out var total))
                evaluatedCount = total;

            var startedUtc = DateTime.SpecifyKind(gen.StartedAt, DateTimeKind.Utc);
            var elapsed = gen.CompletedAt.HasValue
                ? (DateTime.SpecifyKind(gen.CompletedAt.Value, DateTimeKind.Utc) - startedUtc).TotalSeconds
                : (DateTime.UtcNow - startedUtc).TotalSeconds;

            return Results.Ok(new
            {
                gen.GenerationNumber,
                gen.PopulationSize,
                EvaluatedCount = gen.PopulationSize,
                gen.BestResponseTimeMs,
                gen.AvgResponseTimeMs,
                gen.Status,
                gen.StartedAt,
                ElapsedSeconds = Math.Max(0, elapsed)
            });
        });

        group.MapGet("/history", (DbReader db, int last = 100) =>
        {
            var history = db.GetGenerationHistory(last);
            return Results.Ok(history.Select(g => new
            {
                g.GenerationNumber,
                g.BestResponseTimeMs,
                g.AvgResponseTimeMs,
                g.P99ResponseTimeMs,
                g.CompletedAt
            }));
        });

        group.MapGet("/{generationNumber:int}", (DbReader db, int generationNumber) =>
        {
            var gen = db.GetGeneration(generationNumber);
            if (gen is null) return Results.NotFound();
            return Results.Ok(gen);
        });
    }
}
