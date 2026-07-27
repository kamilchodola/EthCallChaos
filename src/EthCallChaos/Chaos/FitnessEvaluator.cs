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

    /// <summary>
    /// Fitness from a re-verified (warm, multi-sample) measurement of a candidate
    /// that looked slow on its first execution.
    /// </summary>
    /// <remarks>
    /// A single slow execution is often a transient artifact — cold state access,
    /// a GC pause, or JIT warmup — not a genuinely heavy call. This rewards
    /// <em>consistent</em> slowness: a low coefficient of variation keeps the full
    /// median, while a high CV (the call is only sporadically slow) decays the
    /// fitness so the GA stops chasing one-off spikes. Consistent timeouts still
    /// score maximal (a call that reliably exhausts the node is the point).
    /// </remarks>
    public double EvaluateRobust(double medianMs, double coefficientOfVariation,
        double timeoutRate, double errorRate, double cvThreshold)
    {
        if (timeoutRate >= 0.5)
            return 100_000;
        if (errorRate >= 0.5)
            return medianMs * 0.1;

        // Consistency factor: 1.0 when CV is at/under threshold, decaying toward 0
        // as variance grows — a sporadically-slow call is demoted, not rewarded.
        double consistency = coefficientOfVariation <= cvThreshold
            ? 1.0
            : cvThreshold / coefficientOfVariation;
        return medianMs * consistency;
    }
}
