using Microsoft.Data.Sqlite;
using Dapper;
using EthCallChaos.Models;

namespace EthCallChaos.Database;

public sealed class DbReader
{
    private readonly string _connectionString;

    public DbReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    private SqliteConnection CreateConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    public IReadOnlyList<LeaderboardEntry> GetLeaderboard(int top = 20, string sortBy = "mean_ms")
    {
        using var conn = CreateConnection();

        var validColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mean_ms", "median_ms", "p99_ms", "std_dev_ms", "rank_position"
        };
        if (!validColumns.Contains(sortBy))
            sortBy = "mean_ms";

        // Using raw interpolation is safe here because sortBy is validated above
        var sql = $"""
            SELECT
                id AS Id,
                test_case_id AS TestCaseId,
                validation_id AS ValidationId,
                rank_position AS RankPosition,
                mean_ms AS MeanMs,
                median_ms AS MedianMs,
                p99_ms AS P99Ms,
                std_dev_ms AS StdDevMs,
                to_address AS ToAddress,
                calldata_preview AS CalldataPreview,
                gas_limit AS GasLimit,
                generation_number AS GenerationNumber,
                first_seen_at AS FirstSeenAt,
                last_validated_at AS LastValidatedAt,
                times_validated AS TimesValidated
            FROM leaderboard
            ORDER BY {sortBy} DESC
            LIMIT @Top;
        """;

        return conn.Query<LeaderboardEntry>(sql, new { Top = top }).AsList();
    }

    public LeaderboardEntry? GetLeaderboardEntry(long testCaseId)
    {
        using var conn = CreateConnection();
        return conn.QuerySingleOrDefault<LeaderboardEntry>("""
            SELECT
                id AS Id,
                test_case_id AS TestCaseId,
                validation_id AS ValidationId,
                rank_position AS RankPosition,
                mean_ms AS MeanMs,
                median_ms AS MedianMs,
                p99_ms AS P99Ms,
                std_dev_ms AS StdDevMs,
                to_address AS ToAddress,
                calldata_preview AS CalldataPreview,
                gas_limit AS GasLimit,
                generation_number AS GenerationNumber,
                first_seen_at AS FirstSeenAt,
                last_validated_at AS LastValidatedAt,
                times_validated AS TimesValidated
            FROM leaderboard
            WHERE test_case_id = @TestCaseId;
        """, new { TestCaseId = testCaseId });
    }

    public Generation? GetCurrentGeneration()
    {
        using var conn = CreateConnection();
        return conn.QuerySingleOrDefault<Generation>("""
            SELECT
                id AS Id,
                generation_number AS GenerationNumber,
                population_size AS PopulationSize,
                best_response_time_ms AS BestResponseTimeMs,
                avg_response_time_ms AS AvgResponseTimeMs,
                p99_response_time_ms AS P99ResponseTimeMs,
                status AS Status,
                started_at AS StartedAt,
                completed_at AS CompletedAt
            FROM generations
            ORDER BY generation_number DESC
            LIMIT 1;
        """);
    }

    public IReadOnlyList<Generation> GetGenerationHistory(int last = 50)
    {
        using var conn = CreateConnection();
        return conn.Query<Generation>("""
            SELECT
                id AS Id,
                generation_number AS GenerationNumber,
                population_size AS PopulationSize,
                best_response_time_ms AS BestResponseTimeMs,
                avg_response_time_ms AS AvgResponseTimeMs,
                p99_response_time_ms AS P99ResponseTimeMs,
                status AS Status,
                started_at AS StartedAt,
                completed_at AS CompletedAt
            FROM generations
            ORDER BY generation_number DESC
            LIMIT @Last;
        """, new { Last = last }).AsList();
    }

    public Generation? GetGeneration(int number)
    {
        using var conn = CreateConnection();
        return conn.QuerySingleOrDefault<Generation>("""
            SELECT
                id AS Id,
                generation_number AS GenerationNumber,
                population_size AS PopulationSize,
                best_response_time_ms AS BestResponseTimeMs,
                avg_response_time_ms AS AvgResponseTimeMs,
                p99_response_time_ms AS P99ResponseTimeMs,
                status AS Status,
                started_at AS StartedAt,
                completed_at AS CompletedAt
            FROM generations
            WHERE generation_number = @Number;
        """, new { Number = number });
    }

    public RunStats GetStats()
    {
        using var conn = CreateConnection();
        return conn.QuerySingle<RunStats>("""
            SELECT
                (SELECT COUNT(*) FROM generations) AS TotalGenerations,
                (SELECT COUNT(*) FROM test_cases) AS TotalTestCases,
                (SELECT COUNT(*) FROM execution_results) AS TotalExecutions,
                (SELECT COUNT(*) FROM validation_results) AS TotalValidations,
                (SELECT COUNT(*) FROM leaderboard) AS LeaderboardSize,
                (SELECT MAX(fitness) FROM test_cases) AS BestFitnessEver,
                (SELECT AVG(response_time_ms) FROM execution_results) AS OverallAvgResponseTimeMs,
                (SELECT MAX(generation_number) FROM generations) AS CurrentGenerationNumber
        """);
    }

    public IReadOnlyList<TimeseriesPoint> GetTimeseries(string metric, int hours = 1)
    {
        using var conn = CreateConnection();
        var cutoff = DateTime.UtcNow.AddHours(-hours).ToString("o");

        return metric.ToLowerInvariant() switch
        {
            "response_time" => conn.Query<TimeseriesPoint>("""
                SELECT executed_at AS Timestamp, response_time_ms AS Value
                FROM execution_results
                WHERE executed_at >= @Cutoff
                ORDER BY executed_at;
            """, new { Cutoff = cutoff }).AsList(),

            "fitness" => conn.Query<TimeseriesPoint>("""
                SELECT created_at AS Timestamp, fitness AS Value
                FROM test_cases
                WHERE created_at >= @Cutoff
                ORDER BY created_at;
            """, new { Cutoff = cutoff }).AsList(),

            "best_per_generation" => conn.Query<TimeseriesPoint>("""
                SELECT started_at AS Timestamp, best_response_time_ms AS Value
                FROM generations
                WHERE started_at >= @Cutoff AND best_response_time_ms IS NOT NULL
                ORDER BY generation_number;
            """, new { Cutoff = cutoff }).AsList(),

            "avg_per_generation" => conn.Query<TimeseriesPoint>("""
                SELECT started_at AS Timestamp, avg_response_time_ms AS Value
                FROM generations
                WHERE started_at >= @Cutoff AND avg_response_time_ms IS NOT NULL
                ORDER BY generation_number;
            """, new { Cutoff = cutoff }).AsList(),

            _ => []
        };
    }

    public IReadOnlyList<ExecutionResult> GetTestCaseExecutions(long testCaseId, int limit = 100)
    {
        using var conn = CreateConnection();
        return conn.Query<ExecutionResult>("""
            SELECT
                id AS Id,
                test_case_id AS TestCaseId,
                response_time_ms AS ResponseTimeMs,
                is_error AS IsError,
                error_message AS ErrorMessage,
                response_size_bytes AS ResponseSizeBytes,
                executed_at AS ExecutedAt
            FROM execution_results
            WHERE test_case_id = @TestCaseId
            ORDER BY executed_at DESC
            LIMIT @Limit;
        """, new { TestCaseId = testCaseId, Limit = limit }).AsList();
    }

    public IReadOnlyList<TestCase> GetTopFitness(int count = 10)
    {
        using var conn = CreateConnection();
        return conn.Query<TestCase>("""
            SELECT
                id AS Id,
                generation_id AS GenerationId,
                to_address AS ToAddress,
                calldata AS Calldata,
                gas_limit AS GasLimit,
                value AS Value,
                block_number AS BlockNumber,
                from_address AS FromAddress,
                origin AS Origin,
                parent_id1 AS ParentId1,
                parent_id2 AS ParentId2,
                use_multicall AS UseMulticall,
                multicall_targets_json AS MulticallTargetsJson,
                fitness AS Fitness,
                created_at AS CreatedAt
            FROM test_cases
            ORDER BY fitness DESC
            LIMIT @Count;
        """, new { Count = count }).AsList();
    }

    public double GetAllTimeBestFitness()
    {
        using var conn = CreateConnection();
        return conn.QuerySingleOrDefault<double>(
            "SELECT COALESCE(MAX(fitness), 0.0) FROM test_cases;");
    }

    public IReadOnlyList<DiscoveredContract> GetTopDiscoveredContracts(int count = 50)
    {
        using var conn = CreateConnection();
        return conn.Query<DiscoveredContract>("""
            SELECT
                id AS Id,
                address AS Address,
                code_size AS CodeSize,
                max_gas_used AS MaxGasUsed,
                times_seen AS TimesSeenInBlocks,
                discovered_by AS DiscoveredBy,
                known_selectors AS KnownSelectors,
                best_probe_time_ms AS BestProbeTimeMs,
                probe_count AS ProbeCount,
                score AS Score,
                discovered_at AS DiscoveredAt,
                last_seen_at AS LastSeenAt
            FROM discovered_contracts
            ORDER BY score DESC
            LIMIT @Count;
        """, new { Count = count }).AsList();
    }

    public int GetDiscoveredContractCount()
    {
        using var conn = CreateConnection();
        return conn.QuerySingle<int>("SELECT COUNT(*) FROM discovered_contracts;");
    }

    public IReadOnlyList<TestCase> GetPopulationForGeneration(int generationId)
    {
        using var conn = CreateConnection();
        return conn.Query<TestCase>("""
            SELECT
                id AS Id,
                generation_id AS GenerationId,
                to_address AS ToAddress,
                calldata AS Calldata,
                gas_limit AS GasLimit,
                value AS Value,
                block_number AS BlockNumber,
                from_address AS FromAddress,
                origin AS Origin,
                parent_id1 AS ParentId1,
                parent_id2 AS ParentId2,
                use_multicall AS UseMulticall,
                multicall_targets_json AS MulticallTargetsJson,
                fitness AS Fitness,
                created_at AS CreatedAt
            FROM test_cases
            WHERE generation_id = @GenerationId
            ORDER BY fitness DESC;
        """, new { GenerationId = generationId }).AsList();
    }
}

public sealed class RunStats
{
    public int TotalGenerations { get; set; }
    public int TotalTestCases { get; set; }
    public int TotalExecutions { get; set; }
    public int TotalValidations { get; set; }
    public int LeaderboardSize { get; set; }
    public double BestFitnessEver { get; set; }
    public double? OverallAvgResponseTimeMs { get; set; }
    public int? CurrentGenerationNumber { get; set; }
}

public sealed class TimeseriesPoint
{
    public DateTime Timestamp { get; set; }
    public double Value { get; set; }
}
