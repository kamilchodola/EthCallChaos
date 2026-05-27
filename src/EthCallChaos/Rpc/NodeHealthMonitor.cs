using System.Diagnostics;
using System.Text.Json;

namespace EthCallChaos.Rpc;

public sealed class NodeHealthMonitor : BackgroundService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<NodeHealthMonitor> _logger;

    private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(30);
    private const int BaselineWindowSize = 20;

    private readonly object _lock = new();
    private readonly Queue<double> _latencyWindow = new();
    private double _baselineLatencyMs;
    private double _currentLatencyMs;
    private int _consecutiveErrors;
    private bool _isHealthy = true;
    private bool _isUnderPressure;
    private string? _lastBlockNumber;

    private static int _requestId = 1_000_000;

    public bool IsHealthy
    {
        get { lock (_lock) return _isHealthy; }
    }

    public bool IsUnderPressure
    {
        get { lock (_lock) return _isUnderPressure; }
    }

    public double CurrentLatencyMs
    {
        get { lock (_lock) return _currentLatencyMs; }
    }

    public double BaselineLatencyMs
    {
        get { lock (_lock) return _baselineLatencyMs; }
    }

    public string? LastBlockNumber
    {
        get { lock (_lock) return _lastBlockNumber; }
    }

    public NodeHealthMonitor(HttpClient httpClient, ILogger<NodeHealthMonitor> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Node health monitor starting");

        // Give the application a moment to start up
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PingNodeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error in health monitor loop");
            }

            try
            {
                await Task.Delay(PingInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("Node health monitor stopped");
    }

    private async Task PingNodeAsync(CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _requestId);
        var request = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "eth_blockNumber",
            @params = Array.Empty<object>(),
            id
        });

        var content = new StringContent(request, System.Text.Encoding.UTF8, "application/json");
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var response = await _httpClient.PostAsync(string.Empty, content, ct);
            stopwatch.Stop();
            var elapsedMs = stopwatch.Elapsed.TotalMilliseconds;

            if (!response.IsSuccessStatusCode)
            {
                RecordError($"HTTP {(int)response.StatusCode}");
                return;
            }

            var responseBody = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(responseBody);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out var errorElement))
            {
                var errorMsg = errorElement.TryGetProperty("message", out var msgProp)
                    ? msgProp.GetString() ?? "Unknown error"
                    : "Unknown error";
                RecordError($"RPC error: {errorMsg}");
                return;
            }

            string? blockNumber = null;
            if (root.TryGetProperty("result", out var resultElement))
            {
                blockNumber = resultElement.GetString();
            }

            RecordSuccess(elapsedMs, blockNumber);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            stopwatch.Stop();
            RecordError("Ping timed out");
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            RecordError($"Connection failed: {ex.Message}");
        }
    }

    private void RecordSuccess(double latencyMs, string? blockNumber)
    {
        bool wasUnhealthy;
        bool pressureChanged;
        bool becameHealthy;

        lock (_lock)
        {
            wasUnhealthy = !_isHealthy;
            var wasPressure = _isUnderPressure;

            _currentLatencyMs = latencyMs;
            _consecutiveErrors = 0;
            _isHealthy = true;

            if (blockNumber is not null)
                _lastBlockNumber = blockNumber;

            // Update rolling baseline
            _latencyWindow.Enqueue(latencyMs);
            if (_latencyWindow.Count > BaselineWindowSize)
                _latencyWindow.Dequeue();

            _baselineLatencyMs = CalculateAverage(_latencyWindow);

            // Under pressure if current latency is more than 2x the baseline
            // Only start checking after we have enough samples for a meaningful baseline
            _isUnderPressure = _latencyWindow.Count >= 5 && latencyMs > _baselineLatencyMs * 2.0;

            becameHealthy = wasUnhealthy;
            pressureChanged = wasPressure != _isUnderPressure;
        }

        if (becameHealthy)
        {
            _logger.LogInformation(
                "Node is healthy again. Latency: {LatencyMs:F1}ms, Block: {BlockNumber}",
                latencyMs, blockNumber);
        }

        if (pressureChanged)
        {
            if (IsUnderPressure)
            {
                _logger.LogWarning(
                    "Node under pressure - latency {LatencyMs:F1}ms exceeds 2x baseline {BaselineMs:F1}ms",
                    latencyMs, BaselineLatencyMs);
            }
            else
            {
                _logger.LogInformation(
                    "Node pressure relieved - latency {LatencyMs:F1}ms, baseline {BaselineMs:F1}ms",
                    latencyMs, BaselineLatencyMs);
            }
        }

        _logger.LogDebug(
            "Health ping: {LatencyMs:F1}ms, baseline: {BaselineMs:F1}ms, block: {BlockNumber}",
            latencyMs, BaselineLatencyMs, blockNumber);
    }

    private void RecordError(string reason)
    {
        bool becameUnhealthy;

        lock (_lock)
        {
            var wasHealthy = _isHealthy;
            _consecutiveErrors++;

            // Mark unhealthy after 3 consecutive errors
            if (_consecutiveErrors >= 3)
                _isHealthy = false;

            becameUnhealthy = wasHealthy && !_isHealthy;
        }

        if (becameUnhealthy)
        {
            _logger.LogWarning(
                "Node marked UNHEALTHY after {Errors} consecutive errors. Last error: {Reason}",
                _consecutiveErrors, reason);
        }
        else
        {
            _logger.LogWarning(
                "Health ping failed ({Errors} consecutive): {Reason}",
                _consecutiveErrors, reason);
        }
    }

    private static double CalculateAverage(Queue<double> values)
    {
        if (values.Count == 0) return 0;

        var sum = 0.0;
        foreach (var v in values)
            sum += v;

        return sum / values.Count;
    }
}
