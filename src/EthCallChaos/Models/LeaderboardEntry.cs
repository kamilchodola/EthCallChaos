namespace EthCallChaos.Models;

public sealed class LeaderboardEntry
{
    public long Id { get; set; }
    public long TestCaseId { get; set; }
    public long ValidationId { get; set; }
    public int RankPosition { get; set; }
    public double MeanMs { get; set; }
    public double MedianMs { get; set; }
    public double P99Ms { get; set; }
    public double StdDevMs { get; set; }
    public string ToAddress { get; set; } = "";
    public string CalldataPreview { get; set; } = "";
    public long GasLimit { get; set; }
    public int GenerationNumber { get; set; }
    public DateTime FirstSeenAt { get; set; }
    public DateTime LastValidatedAt { get; set; }
    public int TimesValidated { get; set; } = 1;
}
