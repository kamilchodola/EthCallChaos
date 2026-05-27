using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Crossover;

/// <summary>
/// For each gene/field, 50% chance of coming from parent A versus parent B.
/// </summary>
public sealed class UniformCrossover : ICrossover
{
    public TestCase Cross(TestCase parentA, TestCase parentB, Random rng)
    {
        return new TestCase
        {
            ToAddress = Pick(rng) ? parentA.ToAddress : parentB.ToAddress,
            Calldata = Pick(rng) ? parentA.Calldata : parentB.Calldata,
            GasLimit = Pick(rng) ? parentA.GasLimit : parentB.GasLimit,
            Value = Pick(rng) ? parentA.Value : parentB.Value,
            BlockNumber = Pick(rng) ? parentA.BlockNumber : parentB.BlockNumber,
            FromAddress = Pick(rng) ? parentA.FromAddress : parentB.FromAddress,
            UseMulticall = Pick(rng) ? parentA.UseMulticall : parentB.UseMulticall,
            MulticallTargetsJson = Pick(rng) ? parentA.MulticallTargetsJson : parentB.MulticallTargetsJson,

            Origin = "crossover",
            ParentId1 = parentA.Id,
            ParentId2 = parentB.Id,
            Fitness = 0,
            CreatedAt = DateTime.UtcNow
        };
    }

    private static bool Pick(Random rng) => rng.Next(2) == 0;
}
