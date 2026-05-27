using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Mutators;

/// <summary>
/// Treats calldata after the 4-byte selector as 32-byte ABI-encoded words
/// and mutates individual argument words.
/// </summary>
public sealed class ArgumentMutator : IMutator
{
    public string Name => "ArgumentMutator";

    /// <summary>
    /// Requires at least 4 bytes selector + 32 bytes (one word) = 68 hex chars after "0x".
    /// </summary>
    public bool CanMutate(TestCase testCase)
    {
        var hex = StripPrefix(testCase.Calldata);
        // 4 bytes selector (8 hex chars) + at least 1 word (64 hex chars) = 136 hex chars
        return hex.Length >= 136;
    }

    public TestCase Mutate(TestCase parent, Random rng)
    {
        var child = Clone(parent);
        child.Origin = "mutation";
        child.ParentId1 = parent.Id;

        var hex = StripPrefix(child.Calldata);
        var selector = hex[..8];
        var argsHex = hex[8..];

        // Number of full 32-byte words
        var wordCount = argsHex.Length / 64;
        if (wordCount == 0) return child;

        // Pick a random word to mutate
        var wordIdx = rng.Next(wordCount);
        var wordStart = wordIdx * 64;
        var wordHex = argsHex.Substring(wordStart, 64);

        var mutatedWord = MutateWord(wordHex, rng);

        var newArgs = argsHex[..wordStart] + mutatedWord + argsHex[(wordStart + 64)..];
        child.Calldata = "0x" + selector + newArgs;

        return child;
    }

    private static string MutateWord(string wordHex, Random rng)
    {
        var strategy = rng.Next(6);
        return strategy switch
        {
            0 => MultiplyByPowerOf10(wordHex, rng),
            1 => 0.ToString("x64"),                          // set to zero
            2 => new string('f', 64),                        // set to max uint256
            3 => RandomWord(rng),                             // completely random
            4 => AddSmallValue(wordHex, rng),                 // add small delta
            5 => SubtractSmallValue(wordHex, rng),            // subtract small delta
            _ => wordHex
        };
    }

    private static string MultiplyByPowerOf10(string wordHex, Random rng)
    {
        // Parse as BigInteger-like using simple approach
        // For simplicity, if the value fits in a ulong, multiply; otherwise random
        if (TryParseUlong(wordHex, out var value))
        {
            int[] powers = [1, 2, 3, 6, 9, 12, 18];
            var power = powers[rng.Next(powers.Length)];
            var multiplier = (ulong)Math.Pow(10, power);

            // Avoid overflow
            if (multiplier != 0 && value <= ulong.MaxValue / multiplier)
            {
                var result = value * multiplier;
                return result.ToString("x64");
            }
        }

        // Fallback: generate a large random value
        return RandomWord(rng);
    }

    private static string AddSmallValue(string wordHex, Random rng)
    {
        if (TryParseUlong(wordHex, out var value))
        {
            var delta = (ulong)rng.Next(1, 1000);
            if (value <= ulong.MaxValue - delta)
                return (value + delta).ToString("x64");
        }
        return wordHex;
    }

    private static string SubtractSmallValue(string wordHex, Random rng)
    {
        if (TryParseUlong(wordHex, out var value))
        {
            var delta = (ulong)rng.Next(1, 1000);
            if (value >= delta)
                return (value - delta).ToString("x64");
        }
        return 0.ToString("x64");
    }

    private static bool TryParseUlong(string hex, out ulong value)
    {
        // A 64-char hex can be up to 256 bits; ulong is 64 bits.
        // Check that upper 48 chars are all zero.
        value = 0;
        var trimmed = hex.TrimStart('0');
        if (trimmed.Length == 0) { value = 0; return true; }
        if (trimmed.Length > 16) return false;
        return ulong.TryParse(trimmed, System.Globalization.NumberStyles.HexNumber, null, out value);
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
