using Microsoft.Data.Sqlite;
using Dapper;
using EthCallChaos.Models;

namespace EthCallChaos.Database;

public sealed class DbWriter
{
    private readonly string _connectionString;

    public DbWriter(string connectionString)
    {
        _connectionString = connectionString;
    }

    private SqliteConnection CreateConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    public int InsertGeneration(Generation generation)
    {
        using var conn = CreateConnection();
        return conn.QuerySingle<int>("""
            INSERT INTO generations (generation_number, population_size, best_response_time_ms, avg_response_time_ms, p99_response_time_ms, status, started_at, completed_at)
            VALUES (@GenerationNumber, @PopulationSize, @BestResponseTimeMs, @AvgResponseTimeMs, @P99ResponseTimeMs, @Status, @StartedAt, @CompletedAt);
            SELECT last_insert_rowid();
        """, new
        {
            generation.GenerationNumber,
            generation.PopulationSize,
            generation.BestResponseTimeMs,
            generation.AvgResponseTimeMs,
            generation.P99ResponseTimeMs,
            generation.Status,
            StartedAt = generation.StartedAt.ToString("o"),
            CompletedAt = generation.CompletedAt?.ToString("o")
        });
    }

    public void UpdateGeneration(Generation generation)
    {
        using var conn = CreateConnection();
        conn.Execute("""
            UPDATE generations
            SET best_response_time_ms = @BestResponseTimeMs,
                avg_response_time_ms  = @AvgResponseTimeMs,
                p99_response_time_ms  = @P99ResponseTimeMs,
                status                = @Status,
                completed_at          = @CompletedAt
            WHERE id = @Id;
        """, new
        {
            generation.Id,
            generation.BestResponseTimeMs,
            generation.AvgResponseTimeMs,
            generation.P99ResponseTimeMs,
            generation.Status,
            CompletedAt = generation.CompletedAt?.ToString("o")
        });
    }

    public long InsertTestCase(TestCase testCase)
    {
        using var conn = CreateConnection();
        return conn.QuerySingle<long>("""
            INSERT INTO test_cases (generation_id, to_address, calldata, gas_limit, value, block_number, from_address, origin, parent_id1, parent_id2, use_multicall, multicall_targets_json, fitness, created_at)
            VALUES (@GenerationId, @ToAddress, @Calldata, @GasLimit, @Value, @BlockNumber, @FromAddress, @Origin, @ParentId1, @ParentId2, @UseMulticall, @MulticallTargetsJson, @Fitness, @CreatedAt);
            SELECT last_insert_rowid();
        """, new
        {
            testCase.GenerationId,
            testCase.ToAddress,
            testCase.Calldata,
            testCase.GasLimit,
            testCase.Value,
            testCase.BlockNumber,
            testCase.FromAddress,
            testCase.Origin,
            testCase.ParentId1,
            testCase.ParentId2,
            UseMulticall = testCase.UseMulticall ? 1 : 0,
            testCase.MulticallTargetsJson,
            testCase.Fitness,
            CreatedAt = testCase.CreatedAt.ToString("o")
        });
    }

    public void InsertTestCases(IEnumerable<TestCase> testCases)
    {
        using var conn = CreateConnection();
        using var transaction = conn.BeginTransaction();
        try
        {
            foreach (var tc in testCases)
            {
                tc.Id = conn.QuerySingle<long>("""
                    INSERT INTO test_cases (generation_id, to_address, calldata, gas_limit, value, block_number, from_address, origin, parent_id1, parent_id2, use_multicall, multicall_targets_json, fitness, created_at)
                    VALUES (@GenerationId, @ToAddress, @Calldata, @GasLimit, @Value, @BlockNumber, @FromAddress, @Origin, @ParentId1, @ParentId2, @UseMulticall, @MulticallTargetsJson, @Fitness, @CreatedAt);
                    SELECT last_insert_rowid();
                """, new
                {
                    tc.GenerationId,
                    tc.ToAddress,
                    tc.Calldata,
                    tc.GasLimit,
                    tc.Value,
                    tc.BlockNumber,
                    tc.FromAddress,
                    tc.Origin,
                    tc.ParentId1,
                    tc.ParentId2,
                    UseMulticall = tc.UseMulticall ? 1 : 0,
                    tc.MulticallTargetsJson,
                    tc.Fitness,
                    CreatedAt = tc.CreatedAt.ToString("o")
                }, transaction);
            }
            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public void UpdateTestCaseFitness(long testCaseId, double fitness)
    {
        using var conn = CreateConnection();
        conn.Execute(
            "UPDATE test_cases SET fitness = @Fitness WHERE id = @Id;",
            new { Id = testCaseId, Fitness = fitness });
    }

    public long InsertExecutionResult(ExecutionResult result)
    {
        using var conn = CreateConnection();
        return conn.QuerySingle<long>("""
            INSERT INTO execution_results (test_case_id, response_time_ms, is_error, error_message, response_size_bytes, executed_at)
            VALUES (@TestCaseId, @ResponseTimeMs, @IsError, @ErrorMessage, @ResponseSizeBytes, @ExecutedAt);
            SELECT last_insert_rowid();
        """, new
        {
            result.TestCaseId,
            result.ResponseTimeMs,
            IsError = result.IsError ? 1 : 0,
            result.ErrorMessage,
            result.ResponseSizeBytes,
            ExecutedAt = result.ExecutedAt.ToString("o")
        });
    }

    public void InsertExecutionResults(IEnumerable<ExecutionResult> results)
    {
        using var conn = CreateConnection();
        using var transaction = conn.BeginTransaction();
        try
        {
            foreach (var r in results)
            {
                r.Id = conn.QuerySingle<long>("""
                    INSERT INTO execution_results (test_case_id, response_time_ms, is_error, error_message, response_size_bytes, executed_at)
                    VALUES (@TestCaseId, @ResponseTimeMs, @IsError, @ErrorMessage, @ResponseSizeBytes, @ExecutedAt);
                    SELECT last_insert_rowid();
                """, new
                {
                    r.TestCaseId,
                    r.ResponseTimeMs,
                    IsError = r.IsError ? 1 : 0,
                    r.ErrorMessage,
                    r.ResponseSizeBytes,
                    ExecutedAt = r.ExecutedAt.ToString("o")
                }, transaction);
            }
            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public long InsertValidationResult(ValidationResult result)
    {
        using var conn = CreateConnection();
        return conn.QuerySingle<long>("""
            INSERT INTO validation_results (test_case_id, run_count, mean_ms, median_ms, std_dev_ms, min_ms, max_ms, p95_ms, p99_ms, coefficient_of_variation, error_rate, is_confirmed_slow, validated_at)
            VALUES (@TestCaseId, @RunCount, @MeanMs, @MedianMs, @StdDevMs, @MinMs, @MaxMs, @P95Ms, @P99Ms, @CoefficientOfVariation, @ErrorRate, @IsConfirmedSlow, @ValidatedAt);
            SELECT last_insert_rowid();
        """, new
        {
            result.TestCaseId,
            result.RunCount,
            result.MeanMs,
            result.MedianMs,
            result.StdDevMs,
            result.MinMs,
            result.MaxMs,
            result.P95Ms,
            result.P99Ms,
            result.CoefficientOfVariation,
            result.ErrorRate,
            IsConfirmedSlow = result.IsConfirmedSlow ? 1 : 0,
            ValidatedAt = result.ValidatedAt.ToString("o")
        });
    }

    public void RefreshLeaderboard(int topN)
    {
        using var conn = CreateConnection();
        using var transaction = conn.BeginTransaction();
        try
        {
            // Preserve first_seen_at and times_validated from existing entries
            var existing = conn.Query<(long TestCaseId, string FirstSeenAt, int TimesValidated)>(
                "SELECT test_case_id, first_seen_at, times_validated FROM leaderboard;",
                transaction: transaction)
                .ToDictionary(x => x.TestCaseId, x => (x.FirstSeenAt, x.TimesValidated));

            conn.Execute("DELETE FROM leaderboard;", transaction: transaction);

            var topCandidates = conn.Query("""
                SELECT
                    vr.id AS ValidationId,
                    vr.test_case_id AS TestCaseId,
                    vr.mean_ms AS MeanMs,
                    vr.median_ms AS MedianMs,
                    vr.p99_ms AS P99Ms,
                    vr.std_dev_ms AS StdDevMs,
                    vr.validated_at AS ValidatedAt,
                    tc.to_address AS ToAddress,
                    tc.calldata AS Calldata,
                    tc.gas_limit AS GasLimit,
                    g.generation_number AS GenerationNumber
                FROM validation_results vr
                JOIN test_cases tc ON tc.id = vr.test_case_id
                JOIN generations g ON g.id = tc.generation_id
                WHERE vr.is_confirmed_slow = 1
                ORDER BY vr.mean_ms DESC
                LIMIT @TopN;
            """, new { TopN = topN }, transaction: transaction);

            var rank = 1;
            foreach (var c in topCandidates)
            {
                string calldataStr = (string)c.Calldata;
                var preview = calldataStr.Length <= 20
                    ? calldataStr
                    : calldataStr[..20] + "...";

                var firstSeen = DateTime.UtcNow.ToString("o");
                var timesValidated = 1;

                if (existing.TryGetValue((long)c.TestCaseId, out var prev))
                {
                    firstSeen = prev.FirstSeenAt;
                    timesValidated = prev.TimesValidated + 1;
                }

                conn.Execute("""
                    INSERT INTO leaderboard (test_case_id, validation_id, rank_position, mean_ms, median_ms, p99_ms, std_dev_ms, to_address, calldata_preview, gas_limit, generation_number, first_seen_at, last_validated_at, times_validated)
                    VALUES (@TestCaseId, @ValidationId, @Rank, @MeanMs, @MedianMs, @P99Ms, @StdDevMs, @ToAddress, @Preview, @GasLimit, @GenerationNumber, @FirstSeen, @LastValidated, @TimesValidated);
                """, new
                {
                    TestCaseId = (long)c.TestCaseId,
                    ValidationId = (long)c.ValidationId,
                    Rank = rank,
                    MeanMs = (double)c.MeanMs,
                    MedianMs = (double)c.MedianMs,
                    P99Ms = (double)c.P99Ms,
                    StdDevMs = (double)c.StdDevMs,
                    ToAddress = (string)c.ToAddress,
                    Preview = preview,
                    GasLimit = (long)c.GasLimit,
                    GenerationNumber = (int)(long)c.GenerationNumber,
                    FirstSeen = firstSeen,
                    LastValidated = ((string)c.ValidatedAt),
                    TimesValidated = timesValidated
                }, transaction);

                rank++;
            }

            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public void UpsertMetadata(string key, string value)
    {
        using var conn = CreateConnection();
        conn.Execute("""
            INSERT INTO run_metadata (key, value) VALUES (@Key, @Value)
            ON CONFLICT(key) DO UPDATE SET value = @Value;
        """, new { Key = key, Value = value });
    }

    public string? GetMetadata(string key)
    {
        using var conn = CreateConnection();
        return conn.QuerySingleOrDefault<string>(
            "SELECT value FROM run_metadata WHERE key = @Key;",
            new { Key = key });
    }

    public void UpsertDiscoveredContract(Models.DiscoveredContract contract)
    {
        using var conn = CreateConnection();
        conn.Execute("""
            INSERT INTO discovered_contracts (address, code_size, max_gas_used, times_seen, discovered_by, known_selectors, best_probe_time_ms, probe_count, score, discovered_at, last_seen_at)
            VALUES (@Address, @CodeSize, @MaxGasUsed, 1, @DiscoveredBy, @KnownSelectors, @BestProbeTimeMs, @ProbeCount, @Score, @DiscoveredAt, @LastSeenAt)
            ON CONFLICT(address) DO UPDATE SET
                code_size = MAX(discovered_contracts.code_size, @CodeSize),
                max_gas_used = MAX(discovered_contracts.max_gas_used, @MaxGasUsed),
                times_seen = discovered_contracts.times_seen + 1,
                known_selectors = COALESCE(@KnownSelectors, discovered_contracts.known_selectors),
                best_probe_time_ms = CASE WHEN @BestProbeTimeMs IS NOT NULL AND (@BestProbeTimeMs > COALESCE(discovered_contracts.best_probe_time_ms, 0)) THEN @BestProbeTimeMs ELSE discovered_contracts.best_probe_time_ms END,
                probe_count = discovered_contracts.probe_count + @ProbeCount,
                score = MAX(discovered_contracts.score, @Score),
                last_seen_at = @LastSeenAt;
        """, new
        {
            contract.Address,
            contract.CodeSize,
            contract.MaxGasUsed,
            contract.DiscoveredBy,
            contract.KnownSelectors,
            contract.BestProbeTimeMs,
            contract.ProbeCount,
            contract.Score,
            DiscoveredAt = contract.DiscoveredAt.ToString("o"),
            LastSeenAt = contract.LastSeenAt.ToString("o")
        });
    }

    public void UpdateContractProbe(string address, double probeTimeMs, string? selectors)
    {
        using var conn = CreateConnection();
        conn.Execute("""
            UPDATE discovered_contracts SET
                best_probe_time_ms = CASE WHEN @ProbeTimeMs > COALESCE(best_probe_time_ms, 0) THEN @ProbeTimeMs ELSE best_probe_time_ms END,
                probe_count = probe_count + 1,
                score = MAX(score, @ProbeTimeMs),
                known_selectors = COALESCE(@Selectors, known_selectors),
                last_seen_at = @Now
            WHERE address = @Address;
        """, new { Address = address, ProbeTimeMs = probeTimeMs, Selectors = selectors, Now = DateTime.UtcNow.ToString("o") });
    }
}
