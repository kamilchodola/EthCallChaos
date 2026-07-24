using EthCallChaos.Database;
using EthCallChaos.Models;
using Microsoft.Data.Sqlite;

namespace EthCallChaos.Workers;

/// <summary>
/// Bounds an evolution run for headless "generate" use (CI corpus production).
/// </summary>
/// <remarks>
/// A no-op unless <c>Generate:Enabled</c> is true, so the normal always-on
/// service is unchanged. When enabled it polls run progress and, once the
/// wall-clock (<c>Generate:DurationSeconds</c>) and/or generation-count
/// (<c>Generate:TargetGenerations</c>) budget is reached, logs a summary,
/// optionally writes a compacted copy of the corpus (<c>Generate:BackupPath</c>,
/// via <c>VACUUM INTO</c>), and asks the host to shut down — which cancels the
/// evolution loop and lets the process exit 0 with the SQLite DB as the artifact.
/// </remarks>
public sealed class GenerateController : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    private readonly ILogger<GenerateController> _logger;
    private readonly IConfiguration _config;
    private readonly DbReader _dbReader;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly string _connectionString;

    public GenerateController(
        ILogger<GenerateController> logger,
        IConfiguration config,
        DbReader dbReader,
        IHostApplicationLifetime lifetime)
    {
        _logger = logger;
        _config = config;
        _dbReader = dbReader;
        _lifetime = lifetime;
        _connectionString = config.GetConnectionString("Sqlite") ?? "Data Source=ethcallchaos.db";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.GetValue("Generate:Enabled", false))
            return;

        int durationSeconds = _config.GetValue("Generate:DurationSeconds", 0);
        int targetGenerations = _config.GetValue("Generate:TargetGenerations", 0);
        string? backupPath = _config["Generate:BackupPath"];

        if (durationSeconds <= 0 && targetGenerations <= 0)
        {
            _logger.LogWarning(
                "Generate:Enabled but neither DurationSeconds nor TargetGenerations is set — not enforcing any stop budget.");
            return;
        }

        DateTime startedAt = DateTime.UtcNow;
        _logger.LogInformation(
            "Generate mode active: durationSeconds={Duration}, targetGenerations={Target}, backupPath={Backup}",
            durationSeconds, targetGenerations, backupPath ?? "<none>");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            double elapsed = (DateTime.UtcNow - startedAt).TotalSeconds;
            int generations = 0;
            try
            {
                generations = _dbReader.GetStats().TotalGenerations;
            }
            catch (Exception ex)
            {
                // The DB may still be warming up on the first polls — keep waiting.
                _logger.LogDebug(ex, "Could not read stats yet");
            }

            bool durationReached = durationSeconds > 0 && elapsed >= durationSeconds;
            bool generationsReached = targetGenerations > 0 && generations >= targetGenerations;

            _logger.LogInformation(
                "Generate progress: elapsed={Elapsed:F0}s generations={Generations}", elapsed, generations);

            if (durationReached || generationsReached)
            {
                _logger.LogInformation(
                    "Generate budget reached ({Reason}) — finalizing corpus.",
                    durationReached ? "duration" : "generations");
                LogSummary();
                if (!string.IsNullOrWhiteSpace(backupPath))
                    WriteCompactCopy(backupPath);
                _lifetime.StopApplication();
                return;
            }
        }
    }

    private void LogSummary()
    {
        try
        {
            RunStats stats = _dbReader.GetStats();
            _logger.LogInformation(
                "Corpus summary: generations={Gen} testCases={Cases} executions={Exec} leaderboard={Lb} bestFitness={Best:F1}",
                stats.TotalGenerations, stats.TotalTestCases, stats.TotalExecutions,
                stats.LeaderboardSize, stats.BestFitnessEver);

            foreach (LeaderboardEntry entry in _dbReader.GetLeaderboard(10, "mean_ms"))
                _logger.LogInformation(
                    "  slow eth_call: mean={Mean:F1}ms p99={P99:F1}ms to={To}",
                    entry.MeanMs, entry.P99Ms, entry.ToAddress);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to log corpus summary");
        }
    }

    private void WriteCompactCopy(string path)
    {
        try
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            // VACUUM INTO takes a consistent snapshot even with the evolution loop
            // still writing, and compacts free pages — the artifact is a clean,
            // minimal copy of the corpus.
            cmd.CommandText = "VACUUM INTO $dest";
            cmd.Parameters.AddWithValue("$dest", path);
            cmd.ExecuteNonQuery();
            _logger.LogInformation("Wrote compacted corpus to {Path}", path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to write compacted corpus to {Path}", path);
        }
    }
}
