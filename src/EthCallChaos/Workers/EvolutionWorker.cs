using EthCallChaos.Chaos;
using EthCallChaos.Chaos.Seeds;
using EthCallChaos.Database;
using EthCallChaos.Models;
using EthCallChaos.Rpc;

namespace EthCallChaos.Workers;

public sealed class EvolutionWorker : BackgroundService
{
    private readonly ILogger<EvolutionWorker> _logger;
    private readonly EthCallClient _ethCallClient;
    private readonly RpcThrottler _throttler;
    private readonly NodeHealthMonitor _healthMonitor;
    private readonly DbWriter _dbWriter;
    private readonly DbReader _dbReader;
    private readonly GeneticAlgorithm _ga;
    private readonly SeedGenerator _seedGenerator;
    private readonly FitnessEvaluator _fitnessEvaluator;
    private readonly IConfiguration _configuration;
    private readonly Random _rng = new();

    public EvolutionWorker(
        ILogger<EvolutionWorker> logger,
        EthCallClient ethCallClient,
        RpcThrottler throttler,
        NodeHealthMonitor healthMonitor,
        DbWriter dbWriter,
        DbReader dbReader,
        GeneticAlgorithm ga,
        SeedGenerator seedGenerator,
        FitnessEvaluator fitnessEvaluator,
        IConfiguration configuration)
    {
        _logger = logger;
        _ethCallClient = ethCallClient;
        _throttler = throttler;
        _healthMonitor = healthMonitor;
        _dbWriter = dbWriter;
        _dbReader = dbReader;
        _ga = ga;
        _seedGenerator = seedGenerator;
        _fitnessEvaluator = fitnessEvaluator;
        _configuration = configuration;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("EvolutionWorker starting");

        // Wait briefly for the application and health monitor to initialize
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        var populationSize = _configuration.GetValue("Evolution:PopulationSize", 200);
        var maxParallelism = _configuration.GetValue("Evolution:MaxParallelism", 8);
        // Re-verification of potentially-slow candidates (see ReverifyFitnessAsync).
        var reverifyThresholdMs = _configuration.GetValue("Evolution:ReverifyThresholdMs", 5.0);
        var reverifySamples = _configuration.GetValue("Evolution:ReverifySamples", 5);
        var reverifyCvThreshold = _configuration.GetValue("Evolution:ReverifyCvThreshold", 0.35);

        // --- Restart recovery ---
        int generationNumber = 0;
        List<TestCase> population;

        var currentGenStr = _dbWriter.GetMetadata("current_generation");
        if (currentGenStr is not null && int.TryParse(currentGenStr, out var lastGen) && lastGen > 0)
        {
            _logger.LogInformation("Restart recovery: found current_generation = {Gen}", lastGen);

            var recovered = _dbReader.GetPopulationForGeneration(lastGen);
            if (recovered is { Count: > 0 })
            {
                population = recovered.ToList();
                generationNumber = lastGen;
                _logger.LogInformation(
                    "Recovered {Count} test cases from generation {Gen}",
                    population.Count, lastGen);
            }
            else
            {
                _logger.LogWarning(
                    "Generation {Gen} had no test cases in DB, generating seed population", lastGen);
                population = _seedGenerator.GenerateInitialPopulation(populationSize);
            }
        }
        else
        {
            _logger.LogInformation("No previous generation found, generating seed population of {Size}", populationSize);
            population = _seedGenerator.GenerateInitialPopulation(populationSize);
        }

        // --- Main evolution loop ---
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                generationNumber++;

                // 1. Create generation record
                var generation = new Generation
                {
                    GenerationNumber = generationNumber,
                    PopulationSize = population.Count,
                    Status = "running",
                    StartedAt = DateTime.UtcNow
                };
                generation.Id = _dbWriter.InsertGeneration(generation);

                // 2. Assign generation ID and insert test cases
                foreach (var tc in population)
                    tc.GenerationId = generation.Id;

                _dbWriter.InsertTestCases(population);

                // 3. Evaluate fitness in parallel
                _logger.LogInformation("Gen {Gen}: starting fitness evaluation of {Count} cases", generationNumber, population.Count);
                await Parallel.ForEachAsync(
                    population,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = maxParallelism,
                        CancellationToken = stoppingToken
                    },
                    async (testCase, ct) =>
                    {
                        try
                        {
                            using var callCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            callCts.CancelAfter(TimeSpan.FromSeconds(5));

                            var result = await _throttler.ExecuteAsync(
                                innerCt => _ethCallClient.ExecuteAsync(
                                    testCase.GetEffectiveToAddress(),
                                    testCase.GetFullCalldata(),
                                    $"0x{testCase.GasLimit:x}",
                                    testCase.Value,
                                    testCase.FromAddress,
                                    testCase.BlockNumber,
                                    innerCt),
                                callCts.Token);

                            var execResult = new ExecutionResult
                            {
                                TestCaseId = testCase.Id,
                                ResponseTimeMs = result.ResponseTimeMs,
                                IsError = result.IsError,
                                ErrorMessage = result.ErrorMessage,
                                ResponseSizeBytes = result.ResponseSizeBytes,
                                ExecutedAt = DateTime.UtcNow
                            };
                            _dbWriter.InsertExecutionResult(execResult);

                            var isTimeout = result.ErrorMessage?.StartsWith("Timeout") == true;

                            double fitness;
                            // A single slow/timeout reading is often transient (cold state, GC,
                            // JIT warmup). Re-verify any "potentially slow" candidate warm across
                            // several samples so the GA evolves toward CONSISTENTLY heavy calls,
                            // not one-off spikes. Light calls skip this (cheap path unchanged).
                            if (result.ResponseTimeMs >= reverifyThresholdMs || isTimeout)
                            {
                                fitness = await ReverifyFitnessAsync(testCase, reverifySamples,
                                    reverifyCvThreshold, ct);
                            }
                            else
                            {
                                fitness = _fitnessEvaluator.Evaluate(
                                    result.ResponseTimeMs, result.IsError, result.ErrorMessage, isTimeout);
                            }

                            testCase.Fitness = fitness;
                            _dbWriter.UpdateTestCaseFitness(testCase.Id, fitness);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex,
                                "Failed to evaluate test case {Id} in generation {Gen}",
                                testCase.Id, generationNumber);
                            testCase.Fitness = 0;
                        }
                    });

                _logger.LogInformation("Gen {Gen}: fitness evaluation complete", generationNumber);

                // 4. Back-pressure: wait if node is under pressure
                if (_healthMonitor.IsUnderPressure)
                {
                    _logger.LogWarning("Node under pressure, pausing for 10 seconds");
                    await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
                }

                // 5. Compute generation stats
                var responseTimes = population
                    .Where(tc => tc.Fitness > 0)
                    .Select(tc => tc.Fitness)
                    .OrderByDescending(f => f)
                    .ToList();

                if (responseTimes.Count > 0)
                {
                    generation.BestResponseTimeMs = responseTimes[0];
                    generation.AvgResponseTimeMs = responseTimes.Average();
                    var p99Index = (int)Math.Ceiling(responseTimes.Count * 0.01) - 1;
                    generation.P99ResponseTimeMs = responseTimes[Math.Max(0, p99Index)];
                }

                generation.Status = "completed";
                generation.CompletedAt = DateTime.UtcNow;
                _dbWriter.UpdateGeneration(generation);

                // 6. Update metadata
                _dbWriter.UpsertMetadata("current_generation", generationNumber.ToString());
                _dbWriter.UpsertMetadata("total_generations", generationNumber.ToString());

                var totalTestCasesStr = _dbWriter.GetMetadata("total_test_cases");
                var totalTestCases = long.TryParse(totalTestCasesStr, out var prev) ? prev : 0;
                _dbWriter.UpsertMetadata("total_test_cases", (totalTestCases + population.Count).ToString());

                var allTimeBest = _dbReader.GetAllTimeBestFitness();
                _dbWriter.UpsertMetadata("best_fitness_ever", allTimeBest.ToString("F2"));

                // 7. Log generation summary
                _logger.LogInformation(
                    "Generation {Gen} completed: size={Size}, best={Best:F1}, avg={Avg:F1}, p99={P99:F1}",
                    generationNumber,
                    population.Count,
                    generation.BestResponseTimeMs ?? 0,
                    generation.AvgResponseTimeMs ?? 0,
                    generation.P99ResponseTimeMs ?? 0);

                // 8. Queue candidates for validation (after warm-up period)
                if (generationNumber >= 20)
                    await QueueValidationCandidatesAsync(population, allTimeBest, stoppingToken);

                // 9. Evolve next generation
                population = _ga.Evolve(
                    population,
                    generationNumber + 1,
                    () => _seedGenerator.GenerateInitialPopulation(populationSize),
                    _rng);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in generation {Gen}, retrying in 5 seconds", generationNumber);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        _logger.LogInformation("EvolutionWorker stopped");
    }

    /// <summary>
    /// Re-measure a candidate that looked slow on its first execution: one warm
    /// call (discarded) to eliminate cold-state/JIT effects, then N measured
    /// calls. Returns a fitness that rewards consistent slowness and demotes
    /// one-off spikes (see FitnessEvaluator.EvaluateRobust).
    /// </summary>
    private async Task<double> ReverifyFitnessAsync(
        TestCase testCase, int samples, double cvThreshold, CancellationToken ct)
    {
        string to = testCase.GetEffectiveToAddress();
        string data = testCase.GetFullCalldata();
        string gas = $"0x{testCase.GasLimit:x}";

        async Task<(double ms, bool err, bool timeout)> OneAsync()
        {
            using var callCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            callCts.CancelAfter(TimeSpan.FromSeconds(5));
            var r = await _throttler.ExecuteAsync(
                innerCt => _ethCallClient.ExecuteAsync(to, data, gas, testCase.Value,
                    testCase.FromAddress, testCase.BlockNumber, innerCt),
                callCts.Token);
            return (r.ResponseTimeMs, r.IsError, r.ErrorMessage?.StartsWith("Timeout") == true);
        }

        try
        {
            await OneAsync(); // warm-up, discarded (kills cold-state / JIT one-offs)

            var times = new List<double>(samples);
            int timeouts = 0, errors = 0;
            for (int i = 0; i < samples; i++)
            {
                (double ms, bool err, bool timeout) = await OneAsync();
                if (timeout) timeouts++;
                else if (err) errors++;
                else times.Add(ms);
            }

            double timeoutRate = (double)timeouts / samples;
            double errorRate = (double)errors / samples;
            if (times.Count == 0)
                return _fitnessEvaluator.EvaluateRobust(0, 0, timeoutRate, errorRate, cvThreshold);

            times.Sort();
            double median = times[times.Count / 2];
            double mean = times.Average();
            double variance = times.Sum(t => (t - mean) * (t - mean)) / times.Count;
            double cv = mean > 0 ? Math.Sqrt(variance) / mean : 0;
            return _fitnessEvaluator.EvaluateRobust(median, cv, timeoutRate, errorRate, cvThreshold);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return 0;
        }
    }

    private async Task QueueValidationCandidatesAsync(
        List<TestCase> population, double allTimeBest, CancellationToken ct)
    {
        var writer = ValidationQueue.Channel.Writer;

        // Per-category: enqueue the top-K fittest in each shape/behaviour category so every category
        // accumulates validated timings. Global-fitness selection alone (below) only ever validates the
        // dominant shape (deep multicalls), starving single-call and low-fan-out categories of any
        // validated data — which is what the per-category export needs to cover the space.
        int perCategory = _configuration.GetValue("Evolution:ValidationPerCategory", 2);
        if (perCategory > 0)
        {
            foreach (var group in population.GroupBy(ScenarioCategory.Of))
            {
                foreach (var tc in group.OrderByDescending(t => t.Fitness).Take(perCategory))
                    await writer.WriteAsync(tc, ct);
            }
        }

        // Top 1% of all-time fitness
        var topAllTime = _dbReader.GetTopFitness(Math.Max(1, population.Count / 100));
        foreach (var tc in topAllTime)
        {
            await writer.WriteAsync(tc, ct);
        }

        // Best in generation if response time > 200ms
        var bestInGen = population.OrderByDescending(tc => tc.Fitness).FirstOrDefault();
        if (bestInGen is not null && bestInGen.Fitness > 200)
        {
            await writer.WriteAsync(bestInGen, ct);
        }

        // Any test case that beats the leaderboard #1
        var leaderboard = _dbReader.GetLeaderboard(1);
        if (leaderboard.Count > 0)
        {
            var leaderboardBest = leaderboard[0].MeanMs;
            foreach (var tc in population.Where(tc => tc.Fitness > leaderboardBest))
            {
                await writer.WriteAsync(tc, ct);
            }
        }
    }
}
