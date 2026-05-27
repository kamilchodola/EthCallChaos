namespace EthCallChaos.Chaos;

public sealed class FitnessEvaluator
{
    /// <summary>
    /// Evaluate how "interesting" a test case result is.
    /// Higher fitness = more interesting for chaos testing.
    /// Timeouts are most interesting (100k), slow successes score high,
    /// fast reverts are least interesting.
    /// </summary>
    public double Evaluate(double responseTimeMs, bool isError, string? errorMessage, bool isTimeout)
    {
        // Timeout — most interesting: the call consumed maximum resources
        if (isTimeout)
            return 100_000;

        // Connection error or malformed response — not useful
        if (isError && errorMessage is not null &&
            (errorMessage.Contains("HttpRequestException", StringComparison.OrdinalIgnoreCase) ||
             errorMessage.Contains("HTTP 5", StringComparison.Ordinal) ||
             errorMessage.Contains("HTTP 4", StringComparison.Ordinal)))
            return 0;

        // Successful call — fitness equals response time (slower = more interesting)
        if (!isError)
            return responseTimeMs;

        // Slow revert (> 200ms) — still interesting, node did real work
        if (responseTimeMs > 200)
            return responseTimeMs * 0.8;

        // Fast revert (<= 200ms) — low interest, trivially rejected
        return responseTimeMs * 0.1;
    }
}
