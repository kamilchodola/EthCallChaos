using Dapper;
using Microsoft.Data.Sqlite;

namespace EthCallChaos.Workers;

public sealed class RetentionWorker : BackgroundService
{
    private readonly ILogger<RetentionWorker> _logger;
    private readonly string _connectionString;

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private const int BatchSize = 10_000;

    public RetentionWorker(ILogger<RetentionWorker> logger, IConfiguration configuration)
    {
        _logger = logger;
        _connectionString = configuration.GetConnectionString("Sqlite")
            ?? "Data Source=ethcallchaos.db";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("RetentionWorker starting");

        // Wait for the system to stabilize before first retention pass
        await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var totalPruned = RunRetention();
                _logger.LogInformation("Retention pass complete: {TotalPruned} rows pruned", totalPruned);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during retention pass");
            }

            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("RetentionWorker stopped");
    }

    private long RunRetention()
    {
        long totalDeleted = 0;

        using var conn = new SqliteConnection(_connectionString);
        conn.Open();

        var cutoff7d = DateTime.UtcNow.AddDays(-7).ToString("o");
        var cutoff30d = DateTime.UtcNow.AddDays(-30).ToString("o");

        // 1. Delete execution_results older than 7 days for non-validated test cases
        totalDeleted += BatchDelete(conn,
            """
            DELETE FROM execution_results
            WHERE id IN (
                SELECT er.id FROM execution_results er
                WHERE er.executed_at < @Cutoff
                  AND er.test_case_id NOT IN (SELECT test_case_id FROM validation_results)
                LIMIT @BatchSize
            )
            """,
            new { Cutoff = cutoff7d, BatchSize });

        // 2. Delete execution_results older than 30 days for validated test cases
        totalDeleted += BatchDelete(conn,
            """
            DELETE FROM execution_results
            WHERE id IN (
                SELECT er.id FROM execution_results er
                WHERE er.executed_at < @Cutoff
                  AND er.test_case_id IN (SELECT test_case_id FROM validation_results)
                LIMIT @BatchSize
            )
            """,
            new { Cutoff = cutoff30d, BatchSize });

        // 3. Delete test cases older than 7 days that are not validated and not in leaderboard
        totalDeleted += BatchDelete(conn,
            """
            DELETE FROM test_cases
            WHERE id IN (
                SELECT tc.id FROM test_cases tc
                WHERE tc.created_at < @Cutoff
                  AND tc.id NOT IN (SELECT test_case_id FROM validation_results)
                  AND tc.id NOT IN (SELECT test_case_id FROM leaderboard)
                LIMIT @BatchSize
            )
            """,
            new { Cutoff = cutoff7d, BatchSize });

        // 4. Incremental vacuum to reclaim space
        conn.Execute("PRAGMA incremental_vacuum(1000);");

        return totalDeleted;
    }

    private long BatchDelete(SqliteConnection conn, string sql, object param)
    {
        long totalDeleted = 0;

        while (true)
        {
            using var transaction = conn.BeginTransaction();
            try
            {
                var deleted = conn.Execute(sql, param, transaction);
                transaction.Commit();

                if (deleted == 0)
                    break;

                totalDeleted += deleted;

                _logger.LogDebug("Retention batch: deleted {Count} rows", deleted);

                if (deleted < BatchSize)
                    break;
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        return totalDeleted;
    }
}
