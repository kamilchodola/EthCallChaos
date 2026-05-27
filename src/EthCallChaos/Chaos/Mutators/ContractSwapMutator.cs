using EthCallChaos.Chaos.Seeds;
using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Mutators;

/// <summary>
/// Swaps to a different contract in the same protocol family.
/// Tries to keep the same function selector if available on the sibling contract,
/// otherwise picks a random function.
/// </summary>
public sealed class ContractSwapMutator : IMutator
{
    public string Name => "ContractSwapMutator";

    public bool CanMutate(TestCase testCase)
    {
        var contract = SeedRegistry.FindByAddress(testCase.ToAddress);
        if (contract is null) return false;

        var siblings = SeedRegistry.GetFamilyMembers(contract.ProtocolFamily);
        return siblings.Length >= 2;
    }

    public TestCase Mutate(TestCase parent, Random rng)
    {
        var child = Clone(parent);
        child.Origin = "mutation";
        child.ParentId1 = parent.Id;

        var currentContract = SeedRegistry.FindByAddress(parent.ToAddress);
        if (currentContract is null) return child;

        var siblings = SeedRegistry.GetFamilyMembers(currentContract.ProtocolFamily)
            .Where(c => !c.Address.Equals(currentContract.Address, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (siblings.Length == 0) return child;

        var newContract = siblings[rng.Next(siblings.Length)];
        child.ToAddress = newContract.Address;

        // Try to find a matching function selector on the new contract
        var currentSelector = GetSelector(parent.Calldata);
        var matchingFunction = Array.Find(newContract.Functions,
            f => StripPrefix(f.Selector).Equals(currentSelector, StringComparison.OrdinalIgnoreCase));

        if (matchingFunction is not null)
        {
            // Keep the same calldata — same function signature
            return child;
        }

        // No matching function; pick a random function and generate new args
        var newFunction = newContract.Functions[rng.Next(newContract.Functions.Length)];
        var newSelector = StripPrefix(newFunction.Selector);
        var args = string.Concat(
            newFunction.ParamTypes.Select(pt => EncodeParam(pt, newContract, rng)));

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
