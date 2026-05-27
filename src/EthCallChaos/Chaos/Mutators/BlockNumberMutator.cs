using EthCallChaos.Chaos.Seeds;
using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Mutators;

/// <summary>
/// Mutates the block number: latest, random recent, or known heavy blocks.
/// </summary>
public sealed class BlockNumberMutator : IMutator
{
    public string Name => "BlockNumberMutator";

    public bool CanMutate(TestCase testCase) => true;

    public TestCase Mutate(TestCase parent, Random rng)
    {
        var child = Clone(parent);
        child.Origin = "mutation";
        child.ParentId1 = parent.Id;

        var strategy = rng.Next(3);
        child.BlockNumber = strategy switch
        {
            0 => "latest",
            1 => RandomRecentBlock(rng),
            2 => KnownHeavyBlock(rng),
            _ => "latest"
        };

        return child;
    }

    private static string RandomRecentBlock(Random rng)
    {
        // Approximate current mainnet block (mid-2026 estimate ~21.5M+)
        // Use a high recent block and subtract a random offset
        const long approximateCurrentBlock = 22_000_000;
        var offset = rng.Next(1, 1000);
        var blockNumber = approximateCurrentBlock - offset;
        return "0x" + blockNumber.ToString("x");
    }

    private static string KnownHeavyBlock(Random rng)
    {
        var block = SeedRegistry.HeavyBlockNumbers[rng.Next(SeedRegistry.HeavyBlockNumbers.Length)];
        return "0x" + block.ToString("x");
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
