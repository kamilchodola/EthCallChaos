using EthCallChaos.Chaos.Crossover;
using EthCallChaos.Chaos.Mutators;
using EthCallChaos.Models;
using Microsoft.Extensions.Logging;

namespace EthCallChaos.Chaos;

public sealed record GeneticAlgorithmConfig
{
    public int PopulationSize { get; init; } = 200;
    public int EliteCount { get; init; } = 10;
    // Fittest kept per ScenarioCategory so every shape keeps evolving toward its own worst case
    // (global-only elitism starves under-represented shapes). 0 disables per-category elitism.
    public int ElitesPerCategory { get; init; } = 2;
    public int TournamentSize { get; init; } = 5;
    public double CrossoverRate { get; init; } = 0.7;
    public double MutationRate { get; init; } = 0.95;
    public double ImmigrationRate { get; init; } = 0.05;
    public int StagnationGenerations { get; init; } = 20;
    public double DiversityThreshold { get; init; } = 0.3;
}

public sealed class GeneticAlgorithm
{
    private readonly List<IMutator> _mutators;
    private readonly List<ICrossover> _crossovers;
    private readonly ILogger _logger;
    private readonly GeneticAlgorithmConfig _config;

    /// <summary>
    /// Weights for selecting which mutator to apply. Higher weight = more likely.
    /// Keys are mutator names.
    /// </summary>
    public Dictionary<string, int> MutationWeights { get; set; } = new();

    // Stagnation tracking
    private double _bestFitnessEver;
    private int _generationsWithoutImprovement;

    public GeneticAlgorithm(
        List<IMutator> mutators,
        List<ICrossover> crossovers,
        ILogger logger,
        GeneticAlgorithmConfig? config = null)
    {
        _mutators = mutators;
        _crossovers = crossovers;
        _logger = logger;
        _config = config ?? new GeneticAlgorithmConfig();

        // Set default weights: equal weight for all mutators
        foreach (var m in _mutators)
            MutationWeights.TryAdd(m.Name, 10);
    }

    /// <summary>
    /// Evolve the current population into a new generation.
    /// </summary>
    /// <param name="currentPopulation">The evaluated population from the previous generation.</param>
    /// <param name="generationId">Generation number for the new offspring.</param>
    /// <param name="generateImmigrants">Factory to produce fresh random test cases.</param>
    /// <param name="rng">Random number generator.</param>
    /// <returns>A new population of test cases ready for evaluation.</returns>
    public List<TestCase> Evolve(
        List<TestCase> currentPopulation,
        int generationId,
        Func<List<TestCase>> generateImmigrants,
        Random rng)
    {
        var population = new Population(currentPopulation);
        var newPopulation = new List<TestCase>();

        // 1. Keep elites — global fittest UNION the fittest per category, so the search keeps depth
        // on the best overall while every shape retains survivors to keep evolving.
        var elites = (_config.ElitesPerCategory > 0
                ? population.GetElitesPerCategory(_config.ElitesPerCategory).Union(population.GetElites(_config.EliteCount))
                : population.GetElites(_config.EliteCount))
            .ToList();
        foreach (var elite in elites)
        {
            var eliteCopy = CloneTestCase(elite);
            eliteCopy.GenerationId = generationId;
            eliteCopy.Origin = "elite";
            eliteCopy.ParentId1 = elite.Id;
            eliteCopy.Fitness = 0;
            newPopulation.Add(eliteCopy);
        }

        _logger.LogDebug(
            "Generation {GenerationId}: Kept {EliteCount} elites, best fitness = {BestFitness:F1}",
            generationId, elites.Count, elites.FirstOrDefault()?.Fitness ?? 0);

        // 2. Track stagnation
        var currentBestFitness = elites.FirstOrDefault()?.Fitness ?? 0;
        if (currentBestFitness > _bestFitnessEver)
        {
            _bestFitnessEver = currentBestFitness;
            _generationsWithoutImprovement = 0;
        }
        else
        {
            _generationsWithoutImprovement++;
        }

        var isStagnating = _generationsWithoutImprovement >= _config.StagnationGenerations;
        if (isStagnating)
        {
            _logger.LogWarning(
                "Generation {GenerationId}: Stagnation detected ({Gens} generations without improvement). " +
                "Resetting 50%% of non-elite population with fresh seeds.",
                generationId, _generationsWithoutImprovement);
            _generationsWithoutImprovement = 0;
        }

        // 3. Check diversity
        var diversity = population.CalculateDiversity();
        var lowDiversity = diversity < _config.DiversityThreshold;

        if (lowDiversity)
        {
            _logger.LogInformation(
                "Generation {GenerationId}: Low diversity ({Diversity:P1}), increasing immigration.",
                generationId, diversity);
        }

        // 4. Calculate how many immigrants
        var targetSize = _config.PopulationSize - newPopulation.Count;
        var immigrantCount = (int)(targetSize * _config.ImmigrationRate);

        if (lowDiversity)
            immigrantCount = Math.Max(immigrantCount, targetSize / 4);

        if (isStagnating)
            immigrantCount = Math.Max(immigrantCount, targetSize / 2);

        // 5. Add immigrants
        if (immigrantCount > 0)
        {
            var immigrants = generateImmigrants();
            for (var i = 0; i < immigrantCount && i < immigrants.Count; i++)
            {
                var immigrant = immigrants[i];
                immigrant.GenerationId = generationId;
                immigrant.Origin = "immigrant";
                immigrant.Fitness = 0;
                newPopulation.Add(immigrant);
            }

            _logger.LogDebug(
                "Generation {GenerationId}: Added {ImmigrantCount} immigrants.",
                generationId, Math.Min(immigrantCount, immigrants.Count));
        }

        // 6. Fill remaining slots via crossover + mutation
        while (newPopulation.Count < _config.PopulationSize)
        {
            TestCase offspring;

            if (rng.NextDouble() < _config.CrossoverRate && _crossovers.Count > 0)
            {
                var parentA = population.SelectParent(rng, _config.TournamentSize);
                var parentB = population.SelectParent(rng, _config.TournamentSize);
                var crossover = _crossovers[rng.Next(_crossovers.Count)];
                offspring = crossover.Cross(parentA, parentB, rng);
            }
            else
            {
                var parent = population.SelectParent(rng, _config.TournamentSize);
                offspring = CloneTestCase(parent);
                offspring.ParentId1 = parent.Id;
                offspring.Origin = "mutation";
            }

            // Apply mutation
            if (rng.NextDouble() < _config.MutationRate)
            {
                var mutator = SelectWeightedMutator(offspring, rng);
                if (mutator is not null)
                {
                    offspring = mutator.Mutate(offspring, rng);
                }
            }

            offspring.GenerationId = generationId;
            offspring.Fitness = 0;
            newPopulation.Add(offspring);
        }

        _logger.LogInformation(
            "Generation {GenerationId}: Produced {Count} offspring (diversity: {Diversity:P1}, stagnation: {Stagnation}/{Threshold})",
            generationId, newPopulation.Count, diversity,
            _generationsWithoutImprovement, _config.StagnationGenerations);

        return newPopulation;
    }

    private IMutator? SelectWeightedMutator(TestCase testCase, Random rng)
    {
        // Build a weighted list of applicable mutators
        var applicable = _mutators
            .Where(m => m.CanMutate(testCase))
            .ToList();

        if (applicable.Count == 0) return null;

        var totalWeight = applicable.Sum(m =>
            MutationWeights.TryGetValue(m.Name, out var w) ? w : 10);

        var roll = rng.Next(totalWeight);
        var cumulative = 0;

        foreach (var mutator in applicable)
        {
            var weight = MutationWeights.TryGetValue(mutator.Name, out var w) ? w : 10;
            cumulative += weight;
            if (roll < cumulative)
                return mutator;
        }

        // Fallback
        return applicable[^1];
    }

    private static TestCase CloneTestCase(TestCase source) => new()
    {
        ToAddress = source.ToAddress,
        Calldata = source.Calldata,
        GasLimit = source.GasLimit,
        Value = source.Value,
        BlockNumber = source.BlockNumber,
        FromAddress = source.FromAddress,
        Origin = source.Origin,
        UseMulticall = source.UseMulticall,
        MulticallTargetsJson = source.MulticallTargetsJson,
        Fitness = 0,
        CreatedAt = DateTime.UtcNow
    };
}
