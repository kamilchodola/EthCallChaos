namespace EthCallChaos.Models;

public sealed class ExecutionResult
{
    public long Id { get; set; }
    public long TestCaseId { get; set; }
    public double ResponseTimeMs { get; set; }
    public bool IsError { get; set; }
    public string? ErrorMessage { get; set; }
    public int? ResponseSizeBytes { get; set; }
    public DateTime ExecutedAt { get; set; } = DateTime.UtcNow;
}
