namespace EthCallChaos.Models;

public sealed class ValidationResult
{
    public long Id { get; set; }
    public long TestCaseId { get; set; }
    public int RunCount { get; set; }
    public double MeanMs { get; set; }
    public double MedianMs { get; set; }
    public double StdDevMs { get; set; }
    public double MinMs { get; set; }
    public double MaxMs { get; set; }
    public double P95Ms { get; set; }
    public double P99Ms { get; set; }
    public double CoefficientOfVariation { get; set; }
    public double ErrorRate { get; set; }
    public bool IsConfirmedSlow { get; set; }
    public DateTime ValidatedAt { get; set; } = DateTime.UtcNow;
}
