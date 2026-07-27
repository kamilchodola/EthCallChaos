using System.Text.Json;
using EthCallChaos.Models;

namespace EthCallChaos.Chaos;

/// <summary>
/// Behavioural / shape partition of a test case — single vs multicall, multicall fan-out, and
/// single-call gas budget. Used to drive per-category evolution (elitism + validation quota) and
/// export so the search covers the space of eth_call shapes instead of collapsing onto whichever
/// single shape scores highest globally (deep multicalls dominate raw response-time fitness).
/// </summary>
public static class ScenarioCategory
{
    public static string Of(TestCase tc)
    {
        if (tc.UseMulticall)
        {
            int n = SubCallCount(tc);
            string bucket = n <= 5 ? "small" : n <= 15 ? "med" : n <= 39 ? "large" : "huge";
            return "multicall/" + bucket;
        }

        long g = tc.GasLimit;
        string gasBucket = g <= 30_000_000 ? "low-gas" : g <= 200_000_000 ? "mid-gas" : "high-gas";
        return "single/" + gasBucket;
    }

    private static int SubCallCount(TestCase tc)
    {
        if (string.IsNullOrEmpty(tc.MulticallTargetsJson))
            return 0;
        try
        {
            return JsonSerializer.Deserialize<List<SubCall>>(tc.MulticallTargetsJson)?.Count ?? 0;
        }
        catch
        {
            return 0;
        }
    }
}
