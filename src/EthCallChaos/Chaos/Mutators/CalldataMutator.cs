using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Mutators;

/// <summary>
/// Raw byte-level mutations on calldata: flip bytes, extend, truncate, duplicate segments.
/// </summary>
public sealed class CalldataMutator : IMutator
{
    public string Name => "CalldataMutator";

    public bool CanMutate(TestCase testCase) => true;

    public TestCase Mutate(TestCase parent, Random rng)
    {
        var child = Clone(parent);
        child.Origin = "mutation";
        child.ParentId1 = parent.Id;

        var hex = StripPrefix(child.Calldata);
        if (hex.Length < 2)
        {
            // If calldata is essentially empty, generate some random bytes
            var randomBytes = new byte[rng.Next(4, 64)];
            rng.NextBytes(randomBytes);
            child.Calldata = "0x" + Convert.ToHexString(randomBytes).ToLowerInvariant();
            return child;
        }

        var bytes = HexToBytes(hex);
        var strategy = rng.Next(4);

        bytes = strategy switch
        {
            0 => FlipRandomBytes(bytes, rng),
            1 => ExtendWithRandomBytes(bytes, rng),
            2 => Truncate(bytes, rng),
            3 => DuplicateSegment(bytes, rng),
            _ => bytes
        };

        child.Calldata = "0x" + Convert.ToHexString(bytes).ToLowerInvariant();
        return child;
    }

    private static byte[] FlipRandomBytes(byte[] data, Random rng)
    {
        var result = (byte[])data.Clone();
        var count = rng.Next(1, Math.Max(2, result.Length / 4));
        for (var i = 0; i < count; i++)
        {
            var idx = rng.Next(result.Length);
            result[idx] = (byte)(result[idx] ^ (byte)rng.Next(1, 256));
        }
        return result;
    }

    private static byte[] ExtendWithRandomBytes(byte[] data, Random rng)
    {
        var extraLength = rng.Next(1, 128);
        var extra = new byte[extraLength];
        rng.NextBytes(extra);
        var result = new byte[data.Length + extraLength];
        data.CopyTo(result, 0);
        extra.CopyTo(result, data.Length);
        return result;
    }

    private static byte[] Truncate(byte[] data, Random rng)
    {
        if (data.Length <= 1) return data;
        var newLength = rng.Next(1, data.Length);
        var result = new byte[newLength];
        Array.Copy(data, result, newLength);
        return result;
    }

    private static byte[] DuplicateSegment(byte[] data, Random rng)
    {
        if (data.Length < 4) return data;
        var segStart = rng.Next(data.Length - 2);
        var segLength = rng.Next(2, Math.Min(data.Length - segStart, 64) + 1);
        var segment = new byte[segLength];
        Array.Copy(data, segStart, segment, 0, segLength);

        var insertPos = rng.Next(data.Length);
        var result = new byte[data.Length + segLength];
        Array.Copy(data, 0, result, 0, insertPos);
        segment.CopyTo(result, insertPos);
        Array.Copy(data, insertPos, result, insertPos + segLength, data.Length - insertPos);
        return result;
    }

    private static string StripPrefix(string hex) =>
        hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? hex[2..] : hex;

    private static byte[] HexToBytes(string hex)
    {
        if (hex.Length % 2 != 0)
            hex = "0" + hex;
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return bytes;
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
