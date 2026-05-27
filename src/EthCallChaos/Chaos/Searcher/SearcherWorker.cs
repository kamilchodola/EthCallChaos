using System.Diagnostics;
using System.Text.Json;
using EthCallChaos.Database;
using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Searcher;

public sealed class SearcherWorker : BackgroundService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<SearcherWorker> _logger;
    private readonly DbWriter _dbWriter;
    private readonly DbReader _dbReader;

    private static readonly string[] ProbeSelectors =
    [
        "0x18160ddd", // totalSupply()
        "0x01e1d114", // totalAssets()
        "0xb0772d0b", // getAllMarkets()
        "0xbf92857c", // getUserAccountData(address)
        "0x50d25bcd", // latestAnswer()
        "0x35ea6a75", // getReserveData(address)
        "0x5e0d443f", // get_dy(int128,int128,uint256)
        "0x99530b06", // pricePerShare()
    ];

    private static readonly string ProbeAddress = "0x47ac0Fb4F2D84898e4D9E7b4DaB3C24507a6D503";

    private long _lastScannedBlock;

    public SearcherWorker(
        HttpClient httpClient,
        ILogger<SearcherWorker> logger,
        DbWriter dbWriter,
        DbReader dbReader)
    {
        _httpClient = httpClient;
        _logger = logger;
        _dbWriter = dbWriter;
        _dbReader = dbReader;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("SearcherWorker starting");
        await Task.Delay(5000, stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var latestBlock = await GetBlockNumberAsync(stoppingToken);
                if (_lastScannedBlock == 0)
                    _lastScannedBlock = latestBlock - 10;

                // Strategy 1: Scan recent block receipts for high-gas contracts
                await ScanRecentBlocksAsync(latestBlock, stoppingToken);

                // Strategy 2: Probe top discovered contracts with heavy function selectors
                await ProbeDiscoveredContractsAsync(stoppingToken);

                _lastScannedBlock = latestBlock;

                var count = _dbReader.GetDiscoveredContractCount();
                _logger.LogInformation(
                    "Searcher cycle complete. Discovered contracts in DB: {Count}, latest block: {Block}",
                    count, latestBlock);

                await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Searcher error, retrying in 30s");
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            }
        }
    }

    private async Task ScanRecentBlocksAsync(long latestBlock, CancellationToken ct)
    {
        // Use eth_getBlockReceipts for the last 3 blocks — gives us gasUsed per tx + target addresses
        var fromBlock = Math.Max(_lastScannedBlock + 1, latestBlock - 2);
        _logger.LogInformation("Scanning blocks {From} to {To}", fromBlock, latestBlock);

        for (var blockNum = fromBlock; blockNum <= latestBlock; blockNum++)
        {
            ct.ThrowIfCancellationRequested();

            var blockHex = $"0x{blockNum:x}";
            var body = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                method = "eth_getBlockReceipts",
                @params = new object[] { blockHex },
                id = 1
            });

            var response = await PostRpcAsync(body, ct);
            if (response is null) continue;

            if (!response.RootElement.TryGetProperty("result", out var receipts)) continue;

            foreach (var receipt in receipts.EnumerateArray())
            {
                var gasUsedHex = receipt.TryGetProperty("gasUsed", out var guProp) ? guProp.GetString() : "0x0";
                var gasUsed = Convert.ToInt64(gasUsedHex ?? "0x0", 16);

                if (gasUsed < 200_000) continue;

                var to = receipt.TryGetProperty("to", out var toProp) && toProp.ValueKind != JsonValueKind.Null
                    ? toProp.GetString() : null;
                if (string.IsNullOrEmpty(to)) continue;

                _dbWriter.UpsertDiscoveredContract(new DiscoveredContract
                {
                    Address = to,
                    MaxGasUsed = gasUsed,
                    DiscoveredBy = "block_scan",
                    Score = gasUsed / 1_000_000.0,
                    DiscoveredAt = DateTime.UtcNow,
                    LastSeenAt = DateTime.UtcNow
                });
            }

            _logger.LogDebug("Scanned block {Block}: processed receipts", blockNum);
        }
    }

    private async Task ProbeDiscoveredContractsAsync(CancellationToken ct)
    {
        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probeCts.CancelAfter(TimeSpan.FromSeconds(60));
        var probeCt = probeCts.Token;

        var contracts = _dbReader.GetTopDiscoveredContracts(5);

        foreach (var contract in contracts)
        {
            if (probeCt.IsCancellationRequested) break;
            ct.ThrowIfCancellationRequested();

            var codeSize = await GetCodeSizeAsync(contract.Address, ct);
            if (codeSize == 0) continue;

            var bestTime = 0.0;
            string? bestSelector = null;

            foreach (var selector in ProbeSelectors)
            {
                ct.ThrowIfCancellationRequested();

                var padded = selector.Length < 10 ? selector : selector;
                var data = padded + "000000000000000000000000" + ProbeAddress[2..] +
                    "0000000000000000000000000000000000000000000000000000000000000000";

                var (timeMs, isError) = await ProbeCallAsync(contract.Address, data, ct);
                if (timeMs > bestTime)
                {
                    bestTime = timeMs;
                    bestSelector = selector;
                }

                if (timeMs > 100 && !isError)
                {
                    var existingSelectors = contract.KnownSelectors ?? "";
                    if (!existingSelectors.Contains(selector))
                    {
                        var updated = string.IsNullOrEmpty(existingSelectors)
                            ? selector
                            : existingSelectors + "," + selector;
                        _dbWriter.UpdateContractProbe(contract.Address, timeMs, updated);
                    }
                }
            }

            if (bestTime > 0)
            {
                _dbWriter.UpsertDiscoveredContract(new DiscoveredContract
                {
                    Address = contract.Address,
                    CodeSize = codeSize,
                    MaxGasUsed = contract.MaxGasUsed,
                    DiscoveredBy = contract.DiscoveredBy,
                    BestProbeTimeMs = bestTime,
                    ProbeCount = ProbeSelectors.Length,
                    Score = Math.Max(contract.Score, bestTime),
                    DiscoveredAt = contract.DiscoveredAt,
                    LastSeenAt = DateTime.UtcNow
                });
            }

            _logger.LogDebug(
                "Probed {Address}: codeSize={CodeSize}, bestTime={BestTime:F1}ms (selector={Selector})",
                contract.Address, codeSize, bestTime, bestSelector);
        }
    }

    private async Task<(double timeMs, bool isError)> ProbeCallAsync(
        string to, string data, CancellationToken ct)
    {
        var rpcBody = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "eth_call",
            @params = new object[]
            {
                new Dictionary<string, string>
                {
                    ["to"] = to,
                    ["data"] = data,
                    ["gas"] = "0x5f5e100"
                },
                "latest"
            },
            id = 1
        });

        var sw = Stopwatch.StartNew();
        try
        {
            var response = await PostRpcAsync(rpcBody, ct);
            sw.Stop();

            if (response is null) return (sw.Elapsed.TotalMilliseconds, true);

            var hasError = response.RootElement.TryGetProperty("error", out _);
            return (sw.Elapsed.TotalMilliseconds, hasError);
        }
        catch
        {
            sw.Stop();
            return (sw.Elapsed.TotalMilliseconds, true);
        }
    }

    private async Task<int> GetCodeSizeAsync(string address, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "eth_getCode",
            @params = new object[] { address, "latest" },
            id = 1
        });

        var response = await PostRpcAsync(body, ct);
        if (response is null) return 0;

        if (!response.RootElement.TryGetProperty("result", out var result)) return 0;
        var code = result.GetString();
        if (code is null or "0x") return 0;

        return (code.Length - 2) / 2;
    }

    private async Task<long> GetBlockNumberAsync(CancellationToken ct)
    {
        var body = """{"jsonrpc":"2.0","method":"eth_blockNumber","params":[],"id":1}""";
        var response = await PostRpcAsync(body, ct);
        if (response is null) return 0;

        if (!response.RootElement.TryGetProperty("result", out var result)) return 0;
        return Convert.ToInt64(result.GetString() ?? "0x0", 16);
    }

    private async Task<JsonDocument?> PostRpcAsync(string body, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync(string.Empty, content, cts.Token);
            var responseBody = await response.Content.ReadAsStringAsync(cts.Token);
            return JsonDocument.Parse(responseBody);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogDebug("RPC call failed: {Message}", ex.Message);
            return null;
        }
    }
}
