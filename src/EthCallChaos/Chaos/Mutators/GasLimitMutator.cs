using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Mutators;

/// <summary>
/// Mutates gas limit to various interesting values: standard, high, extreme, or random.
/// </summary>
public sealed class GasLimitMutator : IMutator
{
    public string Name => "GasLimitMutator";

    public bool CanMutate(TestCase testCase) => true;

    public TestCase Mutate(TestCase parent, Random rng)
    {
        var child = Clone(parent);
        child.Origin = "mutation";
        child.ParentId1 = parent.Id;

        var strategy = rng.Next(5);
        child.GasLimit = strategy switch
        {
            0 => 30_000_000,         // Standard mainnet block gas limit
            1 => 100_000_000,        // ~3x block limit
            2 => 500_000_000,        // 500M — very high
            3 => 1_000_000_000,      // 1B — extreme
            4 => RandomGas(rng),     // Random between 1M and 1B
            _ => 30_000_000
        };

        return child;
    }

    private static long RandomGas(Random rng)
    {
        // Random value between 1_000_000 and 1_000_000_000
        return (long)(rng.NextDouble() * 999_000_000) + 1_000_000;
    }

    private static TestCase Clone(TestCase source) => new()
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
