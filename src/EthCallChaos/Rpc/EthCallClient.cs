using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EthCallChaos.Rpc;

public sealed record EthCallResult(
    double ResponseTimeMs,
    bool IsError,
    string? ErrorMessage,
    string? ResponseData,
    int ResponseSizeBytes);

public sealed class EthCallClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<EthCallClient> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static int _requestId;

    public EthCallClient(HttpClient httpClient, ILogger<EthCallClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<EthCallResult> ExecuteAsync(
        string to,
        string data,
        string gas,
        string value,
        string from,
        string block,
        CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _requestId);

        var callObject = new Dictionary<string, string>
        {
            ["from"] = from,
            ["to"] = to,
            ["gas"] = gas,
            ["value"] = value,
            ["data"] = data
        };

        var rpcRequest = new
        {
            jsonrpc = "2.0",
            method = "eth_call",
            @params = new object[] { callObject, block },
            id
        };

        var jsonContent = JsonSerializer.Serialize(rpcRequest, JsonOptions);
        var content = new StringContent(jsonContent, System.Text.Encoding.UTF8, "application/json");

        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var response = await _httpClient.PostAsync(string.Empty, content, ct);
            stopwatch.Stop();

            var responseBody = await response.Content.ReadAsStringAsync(ct);
            var elapsedMs = stopwatch.Elapsed.TotalMilliseconds;
            var responseSizeBytes = System.Text.Encoding.UTF8.GetByteCount(responseBody);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "HTTP {StatusCode} from node after {ElapsedMs:F1}ms",
                    (int)response.StatusCode, elapsedMs);

                return new EthCallResult(
                    ResponseTimeMs: elapsedMs,
                    IsError: true,
                    ErrorMessage: $"HTTP {(int)response.StatusCode}: {responseBody[..Math.Min(responseBody.Length, 500)]}",
                    ResponseData: null,
                    ResponseSizeBytes: responseSizeBytes);
            }

            using var doc = JsonDocument.Parse(responseBody);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out var errorElement))
            {
                var errorMsg = errorElement.TryGetProperty("message", out var msgProp)
                    ? msgProp.GetString() ?? "Unknown RPC error"
                    : "Unknown RPC error";

                var errorCode = errorElement.TryGetProperty("code", out var codeProp)
                    ? codeProp.GetInt32()
                    : 0;

                _logger.LogDebug(
                    "RPC error {Code}: {Message} after {ElapsedMs:F1}ms",
                    errorCode, errorMsg, elapsedMs);

                return new EthCallResult(
                    ResponseTimeMs: elapsedMs,
                    IsError: true,
                    ErrorMessage: $"RPC error {errorCode}: {errorMsg}",
                    ResponseData: null,
                    ResponseSizeBytes: responseSizeBytes);
            }

            if (root.TryGetProperty("result", out var resultElement))
            {
                var resultData = resultElement.GetString();
                return new EthCallResult(
                    ResponseTimeMs: elapsedMs,
                    IsError: false,
                    ErrorMessage: null,
                    ResponseData: resultData,
                    ResponseSizeBytes: responseSizeBytes);
            }

            return new EthCallResult(
                ResponseTimeMs: elapsedMs,
                IsError: true,
                ErrorMessage: "Response contains neither 'result' nor 'error'",
                ResponseData: null,
                ResponseSizeBytes: responseSizeBytes);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            stopwatch.Stop();
            throw;
        }
        catch (OperationCanceledException)
        {
            // HttpClient timeout surfaces as OperationCanceledException (or its subclass
            // TaskCanceledException) when the caller's token has NOT been cancelled.
            stopwatch.Stop();
            var elapsedMs = stopwatch.Elapsed.TotalMilliseconds;
            _logger.LogWarning("Request timed out after {ElapsedMs:F1}ms", elapsedMs);

            return new EthCallResult(
                ResponseTimeMs: elapsedMs,
                IsError: true,
                ErrorMessage: $"Timeout after {elapsedMs:F0}ms",
                ResponseData: null,
                ResponseSizeBytes: 0);
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            var elapsedMs = stopwatch.Elapsed.TotalMilliseconds;
            _logger.LogError(ex, "HTTP request failed after {ElapsedMs:F1}ms", elapsedMs);

            return new EthCallResult(
                ResponseTimeMs: elapsedMs,
                IsError: true,
                ErrorMessage: $"HttpRequestException: {ex.Message}",
                ResponseData: null,
                ResponseSizeBytes: 0);
        }
    }
}
