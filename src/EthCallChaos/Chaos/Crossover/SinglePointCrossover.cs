using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Crossover;

/// <summary>
/// Takes target genes (ToAddress, Calldata, UseMulticall, MulticallTargetsJson) from parent A,
/// and execution context (GasLimit, Value, BlockNumber, FromAddress) from parent B.
/// </summary>
public sealed class SinglePointCrossover : ICrossover
{
    public TestCase Cross(TestCase parentA, TestCase parentB, Random rng)
    {
        return new TestCase
        {
            // Target genes from parent A
            ToAddress = parentA.ToAddress,
            Calldata = parentA.Calldata,
            UseMulticall = parentA.UseMulticall,
            MulticallTargetsJson = parentA.MulticallTargetsJson,

            // Execution context from parent B
            GasLimit = parentB.GasLimit,
            Value = parentB.Value,
            BlockNumber = parentB.BlockNumber,
            FromAddress = parentB.FromAddress,

            // Metadata
            Origin = "crossover",
            ParentId1 = parentA.Id,
            ParentId2 = parentB.Id,
            Fitness = 0,
            CreatedAt = DateTime.UtcNow
        };
    }
}
