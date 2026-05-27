using EthCallChaos.Database;

namespace EthCallChaos.Api;

public static class TestCaseEndpoints
{
    public static void MapTestCaseEndpoints(this WebApplication app)
    {
        app.MapGet("/api/test-cases/{id:long}/executions", (DbReader db, long id, int limit = 50) =>
        {
            var executions = db.GetTestCaseExecutions(id, limit);
            return Results.Ok(executions.Select(e => new
            {
                e.ResponseTimeMs,
                e.IsError,
                e.ErrorMessage,
                e.ExecutedAt
            }));
        });
    }
}
