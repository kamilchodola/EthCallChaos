using System.Text.Json;
using EthCallChaos.Chaos.Seeds;
using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Mutators;

/// <summary>
/// If not multicall: wraps the original call in a multicall with 1-5 additional random seed calls.
/// If already multicall: adds, removes, or duplicates sub-calls (capped at 20).
/// </summary>
public sealed class MulticallMutator : IMutator
{
    // Deep aggregations are the confirmed heavy class, so allow (and bias toward)
    // larger fan-out than before.
    private const int MaxSubCalls = 50;

    public string Name => "MulticallMutator";

    public bool CanMutate(TestCase testCase) => true;

    public TestCase Mutate(TestCase parent, Random rng)
    {
        var child = Clone(parent);
        child.Origin = "mutation";
        child.ParentId1 = parent.Id;

        if (!parent.UseMulticall)
        {
            WrapInMulticall(child, parent, rng);
        }
        else
        {
            MutateExistingMulticall(child, rng);
        }

        return child;
    }

    private static void WrapInMulticall(TestCase child, TestCase parent, Random rng)
    {
        var subcalls = new List<SubCall>();

        // Include the original call as the first sub-call
        if (!string.IsNullOrEmpty(parent.Calldata) && parent.Calldata != "0x")
        {
            subcalls.Add(new SubCall
            {
                Target = parent.ToAddress,
                Calldata = parent.Calldata,
                AllowFailure = false
            });
        }

        // Add 3-12 random seed calls (heavier aggregations up front)
        var extraCount = rng.Next(3, 13);
        for (var i = 0; i < extraCount; i++)
        {
            subcalls.Add(GenerateRandomSeedSubCall(rng));
        }

        child.ToAddress = MulticallEncoder.Multicall3Address;
        child.Calldata = "0x";
        child.UseMulticall = true;
        child.MulticallTargetsJson = JsonSerializer.Serialize(subcalls);
    }

    private static void MutateExistingMulticall(TestCase child, Random rng)
    {
        List<SubCall> subcalls;
        try
        {
            subcalls = string.IsNullOrEmpty(child.MulticallTargetsJson)
                ? []
                : JsonSerializer.Deserialize<List<SubCall>>(child.MulticallTargetsJson) ?? [];
        }
        catch
        {
            subcalls = [];
        }

        if (subcalls.Count == 0)
        {
            // Generate fresh sub-calls
            var count = rng.Next(3, 10);
            for (var i = 0; i < count; i++)
                subcalls.Add(GenerateRandomSeedSubCall(rng));

            child.MulticallTargetsJson = JsonSerializer.Serialize(subcalls);
            return;
        }

        // Bias toward growing the aggregation (heavier), not shrinking it:
        // 0-2 add, 3 duplicate, 4 remove.
        var strategy = rng.Next(5);
        switch (strategy)
        {
            case 0: // Add sub-calls (grow harder)
            case 1:
            case 2:
                var addCount = rng.Next(2, 7);
                for (var i = 0; i < addCount && subcalls.Count < MaxSubCalls; i++)
                    subcalls.Add(GenerateRandomSeedSubCall(rng));
                break;

            case 4: // Remove a random sub-call
                if (subcalls.Count > 1)
                    subcalls.RemoveAt(rng.Next(subcalls.Count));
                break;

            case 3: // Duplicate a random sub-call
                if (subcalls.Count < MaxSubCalls)
                {
                    var idx = rng.Next(subcalls.Count);
                    var dupe = new SubCall
                    {
                        Target = subcalls[idx].Target,
                        Calldata = subcalls[idx].Calldata,
                        AllowFailure = subcalls[idx].AllowFailure
                    };
                    subcalls.Insert(rng.Next(subcalls.Count + 1), dupe);
                }
                break;
        }

        child.MulticallTargetsJson = JsonSerializer.Serialize(subcalls);
    }

    private static SubCall GenerateRandomSeedSubCall(Random rng)
    {
        var nonMulticallContracts = SeedRegistry.Contracts
            .Where(c => c.Name != "Multicall3")
            .ToArray();

        var contract = nonMulticallContracts[rng.Next(nonMulticallContracts.Length)];
        var function = contract.Functions[rng.Next(contract.Functions.Length)];

        var selector = function.Selector.StartsWith("0x")
            ? function.Selector[2..]
            : function.Selector;

        var args = string.Concat(function.ParamTypes.Select(pt => EncodeParam(pt, rng)));

        return new SubCall
        {
            Target = contract.Address,
            Calldata = "0x" + selector + args,
            AllowFailure = rng.Next(2) == 0
        };
    }

    private static string EncodeParam(string paramType, Random rng)
    {
        return paramType switch
        {
            "address" =>
                StripPrefix(SeedRegistry.KnownAddresses[rng.Next(SeedRegistry.KnownAddresses.Length)])
                    .PadLeft(64, '0'),
            "uint256" => ((long)(rng.NextDouble() * 1_000_000_000_000_000_000)).ToString("x64"),
            "uint24" => new[] { 100, 500, 3000, 10000 }[rng.Next(4)].ToString("x64"),
            "uint160" => 0.ToString("x64"),
            "int128" => rng.Next(3).ToString("x64"),
            "bytes32" => RandomWord(rng),
            _ => RandomWord(rng)
        };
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
