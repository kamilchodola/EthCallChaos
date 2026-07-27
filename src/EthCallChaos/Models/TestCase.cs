namespace EthCallChaos.Models;

public sealed class TestCase
{
    /// <summary>
    /// Upper bound applied to every <see cref="GasLimit"/> assignment. Defaults to the standard
    /// geth/reth <c>rpc.gascap</c> (50M) so evolved cases stay executable — and comparable — across
    /// clients rather than exploiting one node's permissive cap. Set once at startup from
    /// <c>Rpc:MaxGasLimit</c>.
    /// </summary>
    /// <remarks>
    /// A call requesting far more gas than a client's cap is silently clamped by that client, so a
    /// 500M-gas multicall runs the full aggregation on a permissive node but out-of-gas-reverts a
    /// deep sub-call on a capped one — making cross-client timings meaningless. Bounding gas here
    /// keeps the corpus representative and clamps any over-provisioned case already stored in a
    /// loaded corpus DB.
    /// </remarks>
    public static long MaxGasLimit { get; set; } = 50_000_000;

    private long _gasLimit = 30_000_000;

    public long Id { get; set; }
    public int GenerationId { get; set; }
    public string ToAddress { get; set; } = "";
    public string Calldata { get; set; } = "0x";

    /// <summary>Gas cap for the call, clamped to <c>[0, <see cref="MaxGasLimit"/>]</c> on assignment.</summary>
    public long GasLimit
    {
        get => _gasLimit;
        set => _gasLimit = value < 0 ? 0 : value > MaxGasLimit ? MaxGasLimit : value;
    }
    public string Value { get; set; } = "0x0";
    public string BlockNumber { get; set; } = "latest";
    public string FromAddress { get; set; } = "0x0000000000000000000000000000000000000000";
    public string Origin { get; set; } = "random";
    public long? ParentId1 { get; set; }
    public long? ParentId2 { get; set; }
    public bool UseMulticall { get; set; }
    public string? MulticallTargetsJson { get; set; }
    public double Fitness { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public string GetFullCalldata()
    {
        if (!UseMulticall || string.IsNullOrEmpty(MulticallTargetsJson))
            return Calldata;

        return MulticallEncoder.Encode(this);
    }

    public string GetEffectiveToAddress()
    {
        if (UseMulticall)
            return MulticallEncoder.Multicall3Address;

        return ToAddress;
    }
}

public sealed class SubCall
{
    public string Target { get; set; } = "";
    public string Calldata { get; set; } = "0x";
    public bool AllowFailure { get; set; }
}

public static class MulticallEncoder
{
    public const string Multicall3Address = "0xcA11bde05977b3631167028862bE2a173976CA11";
    public const string Aggregate3Selector = "0x82ad56cb";

    public static string Encode(TestCase testCase)
    {
        if (testCase.MulticallTargetsJson is null) return testCase.Calldata;

        var subcalls = System.Text.Json.JsonSerializer.Deserialize<List<SubCall>>(testCase.MulticallTargetsJson);
        if (subcalls is null || subcalls.Count == 0) return testCase.Calldata;

        return EncodeAggregate3(subcalls);
    }

    public static string EncodeAggregate3(List<SubCall> calls)
    {
        var callsEncoded = EncodeCalls(calls);
        return Aggregate3Selector + callsEncoded;
    }

    static string EncodeCalls(List<SubCall> calls)
    {
        var sb = new System.Text.StringBuilder();

        var offset = 32;
        sb.Append(offset.ToString("x64"));

        sb.Append(calls.Count.ToString("x64"));

        var headSize = calls.Count * 32;
        var currentTailOffset = headSize;
        var encodedCalls = new List<string>();

        foreach (var call in calls)
        {
            sb.Append(currentTailOffset.ToString("x64"));
            var encoded = EncodeSingleCall(call);
            encodedCalls.Add(encoded);
            currentTailOffset += encoded.Length / 2;
        }

        foreach (var encoded in encodedCalls)
            sb.Append(encoded);

        return sb.ToString();
    }

    static string EncodeSingleCall(SubCall call)
    {
        var sb = new System.Text.StringBuilder();

        var addr = call.Target.StartsWith("0x") ? call.Target[2..] : call.Target;
        sb.Append(addr.PadLeft(64, '0'));

        sb.Append(call.AllowFailure ? "0000000000000000000000000000000000000000000000000000000000000001"
                                     : "0000000000000000000000000000000000000000000000000000000000000000");

        var calldataHex = call.Calldata.StartsWith("0x") ? call.Calldata[2..] : call.Calldata;
        var calldataBytes = calldataHex.Length / 2;

        sb.Append((96).ToString("x64"));
        sb.Append(calldataBytes.ToString("x64"));

        sb.Append(calldataHex);
        var padding = (32 - calldataBytes % 32) % 32;
        sb.Append(new string('0', padding * 2));

        return sb.ToString();
    }
}
