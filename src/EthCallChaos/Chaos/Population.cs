using EthCallChaos.Models;

namespace EthCallChaos.Chaos;

/// <summary>
/// Manages a population of test cases and provides selection / diversity operations.
/// </summary>
public sealed class Population
{
    private readonly List<TestCase> _individuals;

    public Population(List<TestCase> individuals)
    {
        _individuals = individuals;
    }

    public IReadOnlyList<TestCase> Individuals => _individuals;
    public int Count => _individuals.Count;

    /// <summary>
    /// Tournament selection: pick <paramref name="tournamentSize"/> random individuals
    /// and return the one with the highest fitness.
    /// </summary>
    public TestCase SelectParent(Random rng, int tournamentSize)
    {
        if (_individuals.Count == 0)
            throw new InvalidOperationException("Cannot select from an empty population.");

        TestCase? best = null;

        for (var i = 0; i < tournamentSize; i++)
        {
            var candidate = _individuals[rng.Next(_individuals.Count)];
            if (best is null || candidate.Fitness > best.Fitness)
                best = candidate;
        }

        return best!;
    }

    /// <summary>
    /// Calculate population diversity as the ratio of unique (ToAddress, Calldata prefix) pairs
    /// to total population size. Returns a value between 0.0 and 1.0.
    /// </summary>
    public double CalculateDiversity()
    {
        if (_individuals.Count == 0) return 0;

        var uniquePairs = new HashSet<string>();
        foreach (var tc in _individuals)
        {
            var calldataPrefix = tc.Calldata.Length > 10
                ? tc.Calldata[..10]  // "0x" + first 4 bytes (8 hex chars)
                : tc.Calldata;

            uniquePairs.Add($"{tc.ToAddress.ToLowerInvariant()}:{calldataPrefix.ToLowerInvariant()}");
        }

        return (double)uniquePairs.Count / _individuals.Count;
    }

    /// <summary>
    /// Return the top N individuals by fitness (highest first).
    /// </summary>
    public List<TestCase> GetElites(int count)
    {
        return _individuals
            .OrderByDescending(tc => tc.Fitness)
            .Take(count)
            .ToList();
    }

    /// <summary>
    /// Return the top <paramref name="perCategory"/> individuals by fitness within each
    /// <see cref="ScenarioCategory"/>. Keeping the fittest of every shape alive stops the population
    /// collapsing onto the single globally-dominant shape, so under-represented categories keep
    /// evolving toward their own worst case.
    /// </summary>
    public List<TestCase> GetElitesPerCategory(int perCategory)
    {
        return _individuals
            .GroupBy(ScenarioCategory.Of)
            .SelectMany(g => g.OrderByDescending(tc => tc.Fitness).Take(perCategory))
            .ToList();
    }
}
