namespace EthCallChaos.Models;

public sealed class Generation
{
    public int Id { get; set; }
    public int GenerationNumber { get; set; }
    public int PopulationSize { get; set; }
    public double? BestResponseTimeMs { get; set; }
    public double? AvgResponseTimeMs { get; set; }
    public double? P99ResponseTimeMs { get; set; }
    public string Status { get; set; } = "running";
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
}
