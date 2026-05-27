using EthCallChaos.Chaos.Seeds;
using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Mutators;

/// <summary>
/// Swaps the function selector to a different function on the same contract,
/// generating random arguments for the new function.
/// </summary>
public sealed class FunctionSwapMutator : IMutator
{
    public string Name => "FunctionSwapMutator";

    public bool CanMutate(TestCase testCase)
    {
        var contract = SeedRegistry.FindByAddress(testCase.ToAddress);
        return contract is not null && contract.Functions.Length >= 2;
    }

    public TestCase Mutate(TestCase parent, Random rng)
    {
        var child = Clone(parent);
        child.Origin = "mutation";
        child.ParentId1 = parent.Id;

        var contract = SeedRegistry.FindByAddress(parent.ToAddress);
        if (contract is null) return child;

        // Get current selector
        var currentSelector = GetSelector(parent.Calldata);

        // Pick a different function
        var otherFunctions = contract.Functions
            .Where(f => !f.Selector.EndsWith(currentSelector, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (otherFunctions.Length == 0)
            otherFunctions = contract.Functions;

        var newFunction = otherFunctions[rng.Next(otherFunctions.Length)];
        var newSelector = StripPrefix(newFunction.Selector);

        // Build new arguments for the target function
        var args = string.Concat(
            newFunction.ParamTypes.Select(pt => EncodeParam(pt, contract, rng)));

        child.Calldata = "0x" + newSelector + args;
        return child;
    }

    private static string GetSelector(string calldata)
    {
        var hex = StripPrefix(calldata);
        return hex.Length >= 8 ? hex[..8] : hex;
    }

    private static string EncodeParam(string paramType, SeedContract contract, Random rng)
    {
        return paramType switch
        {
            "address" => EncodeAddress(rng),
            "uint256" or "uint24" or "uint160" => EncodeUint(rng),
            "int128" => rng.Next(3).ToString("x64"),
            "bytes32" => EncodeBytes32(contract, rng),
            _ => RandomWord(rng)
        };
    }

    private static string EncodeAddress(Random rng)
    {
        var addr = SeedRegistry.KnownAddresses[rng.Next(SeedRegistry.KnownAddresses.Length)];
        var hex = StripPrefix(addr);
        return hex.PadLeft(64, '0');
    }

    private static string EncodeUint(Random rng)
    {
        long[] values = [0, 1, 1_000_000, 1_000_000_000_000_000_000, 500, 3000, 10000];
        return values[rng.Next(values.Length)].ToString("x64");
    }

    private static string EncodeBytes32(SeedContract contract, Random rng)
    {
        if (contract.ProtocolFamily.Equals("Balancer", StringComparison.OrdinalIgnoreCase)
            && SeedRegistry.BalancerPoolIds.Length > 0)
        {
            var poolId = SeedRegistry.BalancerPoolIds[rng.Next(SeedRegistry.BalancerPoolIds.Length)];
            return StripPrefix(poolId).PadLeft(64, '0');
        }

        var bytes = new byte[32];
        rng.NextBytes(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string RandomWord(Random rng)
    {
        var bytes = new byte[32];
        rng.NextBytes(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string StripPrefix(string hex) =>
        hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? hex[2..] : hex;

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
