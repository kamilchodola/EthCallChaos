namespace EthCallChaos.Models;

public sealed class DiscoveredContract
{
    public long Id { get; set; }
    public string Address { get; set; } = "";
    public int CodeSize { get; set; }
    public long MaxGasUsed { get; set; }
    public int TimesSeenInBlocks { get; set; } = 1;
    public string DiscoveredBy { get; set; } = "";
    public string? KnownSelectors { get; set; }
    public double? BestProbeTimeMs { get; set; }
    public int ProbeCount { get; set; }
    public double Score { get; set; }
    public DateTime DiscoveredAt { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
}
