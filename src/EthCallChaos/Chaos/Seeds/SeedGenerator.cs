using System.Text.Json;
using EthCallChaos.Database;
using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Seeds;

public sealed class SeedGenerator
{
    // Seeds span a light-to-heavy budget; the top value tracks the executable cap so seeds never
    // exceed what a client will actually run (TestCase.GasLimit clamps regardless).
    private static long[] GasLimits => [1_000_000, TestCase.MaxGasLimit / 2, TestCase.MaxGasLimit];

    private readonly DbReader? _dbReader;

    public SeedGenerator() { }

    public SeedGenerator(DbReader dbReader)
    {
        _dbReader = dbReader;
    }

    public List<TestCase> GenerateInitialPopulation(int targetSize)
    {
        var rng = new Random();
        var cases = new List<TestCase>();

        var discovered = _dbReader?.GetTopDiscoveredContracts(50) ?? [];

        if (discovered.Count > 0)
        {
            var discoveredTarget = (int)(targetSize * 0.5);
            while (cases.Count < discoveredTarget)
            {
                var contract = discovered[rng.Next(discovered.Count)];
                cases.Add(BuildFromDiscovered(contract, rng));
            }
        }

        var contractFunctionPairs = SeedRegistry.Contracts
            .Where(c => c.Name != "Multicall3")
            .SelectMany(c => c.Functions.Select(f => (Contract: c, Function: f)))
            .ToList();

        var registryTarget = (int)(targetSize * 0.7);
        while (cases.Count < registryTarget)
        {
            foreach (var (contract, function) in contractFunctionPairs)
            {
                if (cases.Count >= registryTarget) break;
                cases.Add(BuildTestCase(contract, function, rng));
            }
        }

        while (cases.Count < targetSize)
        {
            cases.Add(BuildMulticallTestCase(rng));
        }

        return cases;
    }

    private static TestCase BuildFromDiscovered(DiscoveredContract contract, Random rng)
    {
        var selectors = (contract.KnownSelectors ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length >= 8)
            .ToArray();

        string calldata;
        if (selectors.Length > 0)
        {
            var selector = selectors[rng.Next(selectors.Length)];
            if (!selector.StartsWith("0x")) selector = "0x" + selector;
            var argCount = rng.Next(0, 5);
            calldata = selector;
            for (var i = 0; i < argCount; i++)
                calldata += RandomWord(rng);
        }
        else
        {
            var randomSelector = "0x" + Convert.ToHexString(new byte[4]).ToLowerInvariant();
            var bytes = new byte[4];
            rng.NextBytes(bytes);
            randomSelector = "0x" + Convert.ToHexString(bytes).ToLowerInvariant();
            calldata = randomSelector + RandomWord(rng);
        }

        return new TestCase
        {
            ToAddress = contract.Address,
            Calldata = calldata,
            GasLimit = GasLimits[rng.Next(GasLimits.Length)],
            FromAddress = SeedRegistry.KnownAddresses[rng.Next(SeedRegistry.KnownAddresses.Length)],
            BlockNumber = "latest",
            Origin = "seed",
            CreatedAt = DateTime.UtcNow
        };
    }

    private static TestCase BuildTestCase(SeedContract contract, SeedFunction function, Random rng)
    {
        var calldata = BuildCalldata(contract, function, rng);

        return new TestCase
        {
            ToAddress = contract.Address,
            Calldata = calldata,
            GasLimit = GasLimits[rng.Next(GasLimits.Length)],
            FromAddress = SeedRegistry.KnownAddresses[rng.Next(SeedRegistry.KnownAddresses.Length)],
            BlockNumber = PickBlockNumber(rng),
            Origin = "seed",
            UseMulticall = false,
            CreatedAt = DateTime.UtcNow
        };
    }

    private static string BuildCalldata(SeedContract contract, SeedFunction function, Random rng)
    {
        var selector = function.Selector.StartsWith("0x")
            ? function.Selector[2..]
            : function.Selector;

        if (function.ParamTypes.Length == 0)
            return "0x" + selector;

        var words = new List<string>();
        foreach (var paramType in function.ParamTypes)
        {
            words.Add(EncodeParam(paramType, contract, rng));
        }

        return "0x" + selector + string.Concat(words);
    }

    private static string EncodeParam(string paramType, SeedContract contract, Random rng)
    {
        return paramType switch
        {
            "address" => EncodeAddress(rng),
            "uint256" => EncodeUint256(rng),
            "uint24" => EncodeUint24(rng),
            "uint160" => EncodeUint160(rng),
            "int128" => EncodeInt128(rng),
            "bytes32" => EncodeBytes32(contract, rng),
            "bytes" => EncodeUniswapPath(rng),
            _ => RandomWord(rng)
        };
    }

    private static string EncodeAddress(Random rng)
    {
        var addr = SeedRegistry.KnownAddresses[rng.Next(SeedRegistry.KnownAddresses.Length)];
        var hex = addr.StartsWith("0x") ? addr[2..] : addr;
        return hex.PadLeft(64, '0');
    }

    private static string EncodeUint256(Random rng)
    {
        // Mix of realistic values: powers of 10, boundary values, random large numbers
        var strategy = rng.Next(5);
        return strategy switch
        {
            0 => PowerOf10(rng),                     // e.g. 1e18 (1 ETH in wei)
            1 => MaxUint256(),                       // type(uint256).max
            2 => 0.ToString("x64"),                  // zero
            3 => RandomLargeUint256(rng),            // random large value
            _ => CommonDefiAmount(rng)               // common DeFi amounts
        };
    }

    private static string EncodeUint24(Random rng)
    {
        // Uniswap V3 fee tiers
        int[] feeTiers = [100, 500, 3000, 10000];
        var fee = feeTiers[rng.Next(feeTiers.Length)];
        return fee.ToString("x64");
    }

    private static string EncodeUint160(Random rng)
    {
        // sqrtPriceLimitX96 — 0 means no limit, which is the common case
        if (rng.Next(3) == 0)
            return 0.ToString("x64");

        // Otherwise a random 160-bit value
        var bytes = new byte[20];
        rng.NextBytes(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant().PadLeft(64, '0');
    }

    private static string EncodeInt128(Random rng)
    {
        // Curve pool indices are small (0, 1, 2)
        var value = rng.Next(3);
        return value.ToString("x64");
    }

    private static string EncodeBytes32(SeedContract contract, Random rng)
    {
        // For Balancer, use known pool IDs
        if (contract.ProtocolFamily.Equals("Balancer", StringComparison.OrdinalIgnoreCase)
            && SeedRegistry.BalancerPoolIds.Length > 0)
        {
            var poolId = SeedRegistry.BalancerPoolIds[rng.Next(SeedRegistry.BalancerPoolIds.Length)];
            var hex = poolId.StartsWith("0x") ? poolId[2..] : poolId;
            return hex.PadLeft(64, '0');
        }

        // Random bytes32
        var bytes = new byte[32];
        rng.NextBytes(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string EncodeUniswapPath(Random rng)
    {
        // Encode a multi-hop Uniswap V3 path: token0 + fee + token1 + fee + token2 ...
        // Each hop is 20 bytes (address) + 3 bytes (fee), final address is 20 bytes
        string[] tokens =
        [
            "C02aaA39b223FE8D0A0e5C4F27eAD9083C756Cc2", // WETH
            "dAC17F958D2ee523a2206206994597C13D831ec7", // USDT
            "A0b86991c6218b36c1d19D4a2e9Eb0cE3606eB48", // USDC
            "6B175474E89094C44Da98b954EedeAC495271d0F", // DAI
            "ae7ab96520DE3A18E5e111B5EaAb095312D7fE84", // stETH
            "2260FAC5E5542a773Aa44fBCfeDf7C193bc2C599"  // WBTC
        ];
        int[] fees = [100, 500, 3000, 10000];

        var hops = rng.Next(2, 5); // 2-4 hops
        var pathHex = tokens[rng.Next(tokens.Length)];
        for (var i = 0; i < hops; i++)
        {
            var fee = fees[rng.Next(fees.Length)];
            pathHex += fee.ToString("x6");
            pathHex += tokens[rng.Next(tokens.Length)];
        }

        // ABI-encode as dynamic bytes: offset + length + data + padding
        var pathBytes = pathHex.Length / 2;
        var encoded = (32).ToString("x64");               // offset to data
        encoded += pathBytes.ToString("x64");               // length
        encoded += pathHex;                                  // data
        var padding = (32 - pathBytes % 32) % 32;
        encoded += new string('0', padding * 2);

        return encoded;
    }

    private static string PowerOf10(Random rng)
    {
        // Common DeFi powers: 1e6 (USDC), 1e8 (BTC decimals), 1e18 (ETH)
        long[] powers = [1_000_000, 100_000_000, 1_000_000_000_000_000_000];
        var value = powers[rng.Next(powers.Length)];
        return value.ToString("x64");
    }

    private static string MaxUint256()
    {
        return new string('f', 64);
    }

    private static string RandomLargeUint256(Random rng)
    {
        var bytes = new byte[32];
        rng.NextBytes(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string CommonDefiAmount(Random rng)
    {
        // Amounts like 1 ETH, 10 ETH, 100 ETH, 1000 USDC, etc.
        // Using hex strings directly for values that exceed long.MaxValue.
        string[] amountsHex =
        [
            "0de0b6b3a7640000",                // 1e18 = 1 ETH
            "8ac7230489e80000",                // 10 ETH (10e18)
            "56bc75e2d63100000",               // 100 ETH (100e18)
            "f4240",                            // 1 USDC (1e6)
            "3b9aca00",                         // 1000 USDC (1e9)
            "5f5e100"                           // 1 WBTC (1e8)
        ];

        var hex = amountsHex[rng.Next(amountsHex.Length)];
        return hex.PadLeft(64, '0');
    }

    private static string RandomWord(Random rng)
    {
        var bytes = new byte[32];
        rng.NextBytes(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string PickBlockNumber(Random rng)
    {
        var strategy = rng.Next(3);
        return strategy switch
        {
            0 => "latest",
            1 => "0x" + SeedRegistry.HeavyBlockNumbers[rng.Next(SeedRegistry.HeavyBlockNumbers.Length)].ToString("x"),
            _ => "latest"
        };
    }

    private TestCase BuildMulticallTestCase(Random rng)
    {
        var subcallCount = rng.Next(5, 16); // 5-15 sub-calls
        var subcalls = new List<SubCall>();

        var nonMulticallContracts = SeedRegistry.Contracts
            .Where(c => c.Name != "Multicall3")
            .ToArray();

        for (var i = 0; i < subcallCount; i++)
        {
            var contract = nonMulticallContracts[rng.Next(nonMulticallContracts.Length)];
            var function = contract.Functions[rng.Next(contract.Functions.Length)];
            var calldata = BuildCalldata(contract, function, rng);

            subcalls.Add(new SubCall
            {
                Target = contract.Address,
                Calldata = calldata,
                AllowFailure = rng.Next(2) == 0
            });
        }

        return new TestCase
        {
            ToAddress = MulticallEncoder.Multicall3Address,
            Calldata = "0x",
            GasLimit = GasLimits[rng.Next(GasLimits.Length)],
            FromAddress = SeedRegistry.KnownAddresses[rng.Next(SeedRegistry.KnownAddresses.Length)],
            BlockNumber = PickBlockNumber(rng),
            Origin = "seed",
            UseMulticall = true,
            MulticallTargetsJson = JsonSerializer.Serialize(subcalls),
            CreatedAt = DateTime.UtcNow
        };
    }
}
