using EthCallChaos.Database;
using EthCallChaos.Models;
using EthCallChaos.Rpc;

namespace EthCallChaos.Workers;

public sealed class ValidationWorker : BackgroundService
{
    private readonly ILogger<ValidationWorker> _logger;
    private readonly EthCallClient _ethCallClient;
    private readonly RpcThrottler _throttler;
    private readonly DbWriter _dbWriter;
    private readonly DbReader _dbReader;
    private readonly IConfiguration _configuration;

    public ValidationWorker(
        ILogger<ValidationWorker> logger,
        EthCallClient ethCallClient,
        RpcThrottler throttler,
        DbWriter dbWriter,
        DbReader dbReader,
        IConfiguration configuration)
    {
        _logger = logger;
        _ethCallClient = ethCallClient;
        _throttler = throttler;
        _dbWriter = dbWriter;
        _dbReader = dbReader;
        _configuration = configuration;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("ValidationWorker starting");

        var reader = ValidationQueue.Channel.Reader;

        await foreach (var testCase in reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ValidateTestCaseAsync(testCase, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to validate test case {Id}", testCase.Id);
            }
        }

        _logger.LogInformation("ValidationWorker stopped");
    }

    private async Task ValidateTestCaseAsync(TestCase testCase, CancellationToken ct)
    {
        _logger.LogInformation(
            "Starting validation for test case {Id} (fitness={Fitness:F1})",
            testCase.Id, testCase.Fitness);

        try
        {
            // Brief pause before starting
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);

            var to = testCase.GetEffectiveToAddress();
            var data = testCase.GetFullCalldata();
            var gas = $"0x{testCase.GasLimit:x}";
            var value = testCase.Value;
            var from = testCase.FromAddress;
            var block = testCase.BlockNumber;

            // 3. Warmup: 5 calls, discard results
            for (var i = 0; i < 5; i++)
            {
                await _ethCallClient.ExecuteAsync(to, data, gas, value, from, block, ct);
                await Task.Delay(20, ct);
            }

            // 4. Measure: 100 sequential direct calls (no throttler)
            var executionResults = new List<ExecutionResult>(100);
            var responseTimes = new List<double>(100);
            var errorCount = 0;

            for (var i = 0; i < 100; i++)
            {
                var result = await _ethCallClient.ExecuteAsync(to, data, gas, value, from, block, ct);

                var execResult = new ExecutionResult
                {
                    TestCaseId = testCase.Id,
                    ResponseTimeMs = result.ResponseTimeMs,
                    IsError = result.IsError,
                    ErrorMessage = result.ErrorMessage,
                    ResponseSizeBytes = result.ResponseSizeBytes,
                    ExecutedAt = DateTime.UtcNow
                };
                executionResults.Add(execResult);
                responseTimes.Add(result.ResponseTimeMs);

                if (result.IsError)
                    errorCount++;

                await Task.Delay(20, ct);
            }

            // 5. Record all execution results in DB
            _dbWriter.InsertExecutionResults(executionResults);

            // 6. Compute statistics
            var sorted = responseTimes.OrderBy(x => x).ToList();

            var mean = Stats.Mean(sorted);
            var median = Stats.Percentile(sorted, 50);
            var stddev = Stats.StdDev(sorted, mean);
            var p95 = Stats.Percentile(sorted, 95);
            var p99 = Stats.Percentile(sorted, 99);
            var min = sorted[0];
            var max = sorted[^1];
            var cv = mean > 0 ? stddev / mean : 0;
            var errorRate = (double)errorCount / responseTimes.Count;

            // 7. IQR-based outlier removal for trimmed mean
            var q1 = Stats.Percentile(sorted, 25);
            var q3 = Stats.Percentile(sorted, 75);
            var iqr = q3 - q1;
            var lowerBound = q1 - 1.5 * iqr;
            var upperBound = q3 + 1.5 * iqr;
            var trimmed = sorted.Where(x => x >= lowerBound && x <= upperBound).ToList();
            var trimmedMean = trimmed.Count > 0 ? Stats.Mean(trimmed) : mean;

            // 8. Determine if confirmed slow. Thresholds are configurable so CI
            // runs against a fast local node can rank sub-millisecond cases.
            var minMeanMs = _configuration.GetValue("Validation:MinMeanThresholdMs", 200.0);
            var maxCv = _configuration.GetValue("Validation:MaxCoefficientOfVariation", 0.3);
            var isConfirmedSlow = cv < maxCv && errorRate < 0.5 && trimmedMean > minMeanMs;

            // 9. Insert validation result
            var validationResult = new ValidationResult
            {
                TestCaseId = testCase.Id,
                RunCount = responseTimes.Count,
                MeanMs = trimmedMean,
                MedianMs = median,
                StdDevMs = stddev,
                MinMs = min,
                MaxMs = max,
                P95Ms = p95,
                P99Ms = p99,
                CoefficientOfVariation = cv,
                ErrorRate = errorRate,
                IsConfirmedSlow = isConfirmedSlow,
                ValidatedAt = DateTime.UtcNow
            };
            _dbWriter.InsertValidationResult(validationResult);

            // 10. Refresh leaderboard if confirmed slow
            if (isConfirmedSlow)
            {
                _dbWriter.RefreshLeaderboard(50);
                _logger.LogInformation(
                    "Test case {Id} CONFIRMED SLOW - leaderboard refreshed", testCase.Id);
            }

            // 12. Log detailed results
            _logger.LogInformation(
                "Validation complete for test case {Id}: " +
                "mean={Mean:F1}ms, median={Median:F1}ms, stddev={StdDev:F1}ms, " +
                "p95={P95:F1}ms, p99={P99:F1}ms, min={Min:F1}ms, max={Max:F1}ms, " +
                "CV={CV:F3}, errorRate={ErrorRate:P1}, trimmedMean={TrimmedMean:F1}ms, " +
                "confirmedSlow={Confirmed}",
                testCase.Id, mean, median, stddev, p95, p99, min, max,
                cv, errorRate, trimmedMean, isConfirmedSlow);
        }
        finally
        {
        }
    }

    private static class Stats
    {
        public static double Mean(List<double> sorted)
        {
            if (sorted.Count == 0) return 0;
            var sum = 0.0;
            foreach (var v in sorted)
                sum += v;
            return sum / sorted.Count;
        }

        public static double StdDev(List<double> sorted, double mean)
        {
            if (sorted.Count < 2) return 0;
            var sumSquaredDiffs = 0.0;
            foreach (var v in sorted)
            {
                var diff = v - mean;
                sumSquaredDiffs += diff * diff;
            }
            return Math.Sqrt(sumSquaredDiffs / (sorted.Count - 1));
        }

        public static double Percentile(List<double> sorted, double percentile)
        {
            if (sorted.Count == 0) return 0;
            if (sorted.Count == 1) return sorted[0];

            var rank = percentile / 100.0 * (sorted.Count - 1);
            var lower = (int)Math.Floor(rank);
            var upper = (int)Math.Ceiling(rank);
            var fraction = rank - lower;

            if (lower == upper || upper >= sorted.Count)
                return sorted[lower];

            return sorted[lower] + fraction * (sorted[upper] - sorted[lower]);
        }
    }
}
