using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Mutators;

/// <summary>
/// Mutates gas limit across the range a real client will actually execute — from a tight budget
/// that forces early out-of-gas up to the configured cap (<see cref="TestCase.MaxGasLimit"/>).
/// </summary>
/// <remarks>
/// Values above the cap are pointless: every client clamps eth_call gas to its <c>rpc.gascap</c>,
/// so a super-cap request just runs at the cap on one node and reverts on a stricter one. The
/// strategies therefore stay at or below the cap and <see cref="TestCase.GasLimit"/> clamps anything
/// that would still exceed it.
/// </remarks>
public sealed class GasLimitMutator : IMutator
{
    public string Name => "GasLimitMutator";

    public bool CanMutate(TestCase testCase) => true;

    public TestCase Mutate(TestCase parent, Random rng)
    {
        var child = Clone(parent);
        child.Origin = "mutation";
        child.ParentId1 = parent.Id;

        long cap = TestCase.MaxGasLimit;
        var strategy = rng.Next(5);
        child.GasLimit = strategy switch
        {
            0 => 100_000,            // Tight budget — forces early out-of-gas on non-trivial calls
            1 => 1_000_000,          // Light call
            2 => cap / 2,            // Mid budget
            3 => cap,                // Heaviest a client will execute
            4 => RandomGas(rng, cap),
            _ => cap
        };

        return child;
    }

    private static long RandomGas(Random rng, long cap)
    {
        // Random value between 100_000 and the cap.
        const long min = 100_000;
        return min + (long)(rng.NextDouble() * (cap - min));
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
