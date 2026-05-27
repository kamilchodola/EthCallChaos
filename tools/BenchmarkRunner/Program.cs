using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;

SQLitePCL.Batteries.Init();

var dbPath = GetArg(args, "--db") ?? FindDb();
var nodeUrl = GetArg(args, "--node") ?? "http://38.154.254.162:8545";
var outputDir = GetArg(args, "--output") ?? "benchmarks";
var label = GetArg(args, "--label") ?? "";
var rpsArg = GetArg(args, "--rps");

if (dbPath is null)
{
    Console.Error.WriteLine("ERROR: Cannot find ethcallchaos.db. Use --db <path> to specify.");
    return 1;
}

if (rpsArg is not null)
    return await RunLoadTest(args, dbPath, nodeUrl, outputDir, label, int.Parse(rpsArg));
else
    return await RunBenchmark(args, dbPath, nodeUrl, outputDir, label);

// ============================================================
// MODE 1: Sequential benchmark (default)
// ============================================================
static async Task<int> RunBenchmark(string[] args, string dbPath, string nodeUrl, string outputDir, string label)
{
    var runs = int.Parse(GetArg(args, "--runs") ?? "50");
    var top = int.Parse(GetArg(args, "--top") ?? "10");
    var warmup = int.Parse(GetArg(args, "--warmup") ?? "5");
    var delayMs = int.Parse(GetArg(args, "--delay") ?? "20");

    Console.WriteLine("EthCallChaos Benchmark Runner");
    Console.WriteLine($"  DB:      {dbPath}");
    Console.WriteLine($"  Node:    {nodeUrl}");
    Console.WriteLine($"  Top:     {top} cases");
    Console.WriteLine($"  Runs:    {runs} per case (+ {warmup} warmup)");
    Console.WriteLine($"  Delay:   {delayMs}ms between calls");
    if (!string.IsNullOrEmpty(label))
        Console.WriteLine($"  Label:   {label}");
    Console.WriteLine();

    var cases = LoadCases(dbPath, top);
    if (cases.Count == 0) { Console.Error.WriteLine("ERROR: No test cases found. Run the main tool first."); return 1; }
    Console.WriteLine($"Loaded {cases.Count} cases.");
    Console.WriteLine();

    using var httpClient = new HttpClient { BaseAddress = new Uri(nodeUrl), Timeout = TimeSpan.FromSeconds(30) };
    var results = new List<BenchmarkResult>();
    var runTimestamp = DateTime.UtcNow;

    foreach (var bc in cases)
    {
        var effectiveTo = bc.GetEffectiveTo();
        var rpcBody = bc.BuildRpcBody();
        Console.Write($"  Case #{bc.Rank} (id={bc.TestCaseId}, to={effectiveTo[..10]}...) ");

        for (int i = 0; i < warmup; i++)
        {
            await CallRpcAsync(httpClient, rpcBody);
            if (delayMs > 0) await Task.Delay(delayMs);
        }

        var timings = new List<double>();
        int errors = 0;
        for (int i = 0; i < runs; i++)
        {
            var (timeMs, isError) = await CallRpcAsync(httpClient, rpcBody);
            timings.Add(timeMs);
            if (isError) errors++;
            if (delayMs > 0) await Task.Delay(delayMs);
        }

        timings.Sort();
        var trimmed = TrimIqr(timings);
        var result = new BenchmarkResult
        {
            TestCaseId = bc.TestCaseId, Rank = bc.Rank, ToAddress = effectiveTo,
            GasLimit = bc.GasLimit, BlockNumber = bc.BlockNumber,
            CalldataLength = bc.GetFullCalldata().Length / 2, UseMulticall = bc.UseMulticall,
            LeaderboardMeanMs = bc.LeaderboardMeanMs,
            MeanMs = timings.Average(),
            TrimmedMeanMs = trimmed.Count > 0 ? trimmed.Average() : timings.Average(),
            MedianMs = Percentile(timings, 0.50), P95Ms = Percentile(timings, 0.95),
            P99Ms = Percentile(timings, 0.99), MinMs = timings[0], MaxMs = timings[^1],
            StdDevMs = StdDev(timings), ErrorCount = errors, Runs = runs
        };
        results.Add(result);
        Console.WriteLine($"mean={result.MeanMs:F1}ms median={result.MedianMs:F1}ms p99={result.P99Ms:F1}ms (leaderboard={result.LeaderboardMeanMs:F1}ms)");
    }

    Directory.CreateDirectory(outputDir);
    var ts = runTimestamp.ToString("yyyy-MM-dd_HHmmss");
    var labelPart = string.IsNullOrEmpty(label) ? "" : $"_{label}";
    var csvPath = Path.Combine(outputDir, $"benchmark_{ts}{labelPart}.csv");

    await using var writer = new StreamWriter(csvPath, false, Encoding.UTF8);
    await writer.WriteLineAsync("run_timestamp,label,rank,test_case_id,to_address,gas_limit,block_number," +
        "calldata_bytes,use_multicall,runs,leaderboard_mean_ms," +
        "mean_ms,trimmed_mean_ms,median_ms,p95_ms,p99_ms,min_ms,max_ms,std_dev_ms,error_count");

    foreach (var r in results)
    {
        await writer.WriteLineAsync(string.Join(",",
            runTimestamp.ToString("o"), CsvEscape(label), r.Rank, r.TestCaseId,
            r.ToAddress, r.GasLimit, r.BlockNumber, r.CalldataLength,
            r.UseMulticall ? 1 : 0, r.Runs,
            Fmt(r.LeaderboardMeanMs), Fmt(r.MeanMs), Fmt(r.TrimmedMeanMs),
            Fmt(r.MedianMs), Fmt(r.P95Ms), Fmt(r.P99Ms),
            Fmt(r.MinMs), Fmt(r.MaxMs), Fmt(r.StdDevMs), r.ErrorCount));
    }

    Console.WriteLine($"\nResults written to: {csvPath}\n");
    Console.WriteLine("=== SUMMARY ===");
    PrintBenchmarkSummary(results);
    return 0;
}

// ============================================================
// MODE 2: RPS load test (--rps N)
// ============================================================
static async Task<int> RunLoadTest(string[] args, string dbPath, string nodeUrl, string outputDir, string label, int targetRps)
{
    var totalRequests = int.Parse(GetArg(args, "--count") ?? "10000");
    var caseIdArg = GetArg(args, "--case-id");
    var top = int.Parse(GetArg(args, "--top") ?? "1");
    var maxConcurrency = int.Parse(GetArg(args, "--concurrency") ?? "0");
    if (maxConcurrency <= 0) maxConcurrency = Math.Max(targetRps * 2, 50);

    Console.WriteLine("EthCallChaos Load Test (RPS mode)");
    Console.WriteLine($"  DB:           {dbPath}");
    Console.WriteLine($"  Node:         {nodeUrl}");
    Console.WriteLine($"  Target RPS:   {targetRps}");
    Console.WriteLine($"  Total:        {totalRequests} requests");
    Console.WriteLine($"  Concurrency:  {maxConcurrency} max in-flight");
    if (!string.IsNullOrEmpty(label))
        Console.WriteLine($"  Label:        {label}");

    BenchmarkCase testCase;
    if (caseIdArg is not null)
    {
        var caseId = long.Parse(caseIdArg);
        var connStr = $"Data Source={dbPath};Mode=ReadOnly";
        using var conn = new SqliteConnection(connStr);
        conn.Open();
        var tc = conn.QuerySingleOrDefault<BenchmarkCase>("""
            SELECT id AS TestCaseId, 1 AS Rank, fitness AS LeaderboardMeanMs,
                   to_address AS ToAddress, calldata AS Calldata, gas_limit AS GasLimit,
                   value AS Value, block_number AS BlockNumber, from_address AS FromAddress,
                   use_multicall AS UseMulticall, multicall_targets_json AS MulticallTargetsJson
            FROM test_cases WHERE id = @Id;
        """, new { Id = caseId });
        if (tc is null) { Console.Error.WriteLine($"ERROR: Test case {caseId} not found."); return 1; }
        testCase = tc;
    }
    else
    {
        var cases = LoadCases(dbPath, top);
        if (cases.Count == 0) { Console.Error.WriteLine("ERROR: No test cases found."); return 1; }
        testCase = cases[0];
    }

    var effectiveTo = testCase.GetEffectiveTo();
    Console.WriteLine($"  Case:         #{testCase.TestCaseId} -> {effectiveTo}");
    Console.WriteLine();

    var rpcBody = testCase.BuildRpcBody();
    var semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);
    var secondBuckets = new ConcurrentDictionary<int, SecondBucket>();
    var allTimings = new ConcurrentBag<double>();
    var totalErrors = 0;
    var totalSent = 0;

    var intervalMs = 1000.0 / targetRps;
    var globalSw = Stopwatch.StartNew();

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

    Console.WriteLine(string.Format("{0,8} {1,10} {2,10} {3,10} {4,10} {5,10} {6,8}",
        "Elapsed", "Sent", "ActualRPS", "Mean", "P99", "InFlight", "Errors"));
    Console.WriteLine(new string('-', 78));

    var printTask = Task.Run(async () =>
    {
        var lastPrinted = -1;
        while (!cts.Token.IsCancellationRequested)
        {
            await Task.Delay(1000, cts.Token).ContinueWith(_ => { });
            var sec = (int)globalSw.Elapsed.TotalSeconds;
            if (sec == lastPrinted) continue;
            lastPrinted = sec;

            var prevSec = sec - 1;
            if (secondBuckets.TryGetValue(prevSec, out var bucket) && bucket.Timings.Count > 0)
            {
                var sorted = bucket.Timings.OrderBy(t => t).ToList();
                var mean = sorted.Average();
                var p99 = Percentile(sorted, 0.99);
                var inFlight = maxConcurrency - semaphore.CurrentCount;
                Console.WriteLine(string.Format("{0,7}s {1,10} {2,10} {3,9}ms {4,9}ms {5,10} {6,8}",
                    sec, Volatile.Read(ref totalSent), sorted.Count,
                    mean.ToString("F1"), p99.ToString("F1"), inFlight, Volatile.Read(ref totalErrors)));
            }
        }
    });

    var tasks = new List<Task>();
    using var httpClient = new HttpClient { BaseAddress = new Uri(nodeUrl), Timeout = TimeSpan.FromSeconds(30) };

    for (int i = 0; i < totalRequests; i++)
    {
        if (cts.Token.IsCancellationRequested) break;

        var targetTime = i * intervalMs;
        var elapsed = globalSw.Elapsed.TotalMilliseconds;
        if (targetTime > elapsed)
            await Task.Delay(TimeSpan.FromMilliseconds(targetTime - elapsed), cts.Token)
                .ContinueWith(_ => { });

        await semaphore.WaitAsync(cts.Token);
        Interlocked.Increment(ref totalSent);

        var capturedSw = globalSw;
        tasks.Add(Task.Run(async () =>
        {
            try
            {
                var (timeMs, isError) = await CallRpcAsync(httpClient, rpcBody);
                allTimings.Add(timeMs);
                if (isError) Interlocked.Increment(ref totalErrors);

                var sec = (int)capturedSw.Elapsed.TotalSeconds;
                var bucket = secondBuckets.GetOrAdd(sec, _ => new SecondBucket());
                bucket.Timings.Add(timeMs);
                if (isError) Interlocked.Increment(ref bucket.Errors);
            }
            finally
            {
                semaphore.Release();
            }
        }));
    }

    await Task.WhenAll(tasks);
    globalSw.Stop();
    cts.Cancel();
    try { await printTask; } catch { }

    Console.WriteLine(new string('-', 78));

    var allSorted = allTimings.OrderBy(t => t).ToList();
    if (allSorted.Count == 0) { Console.Error.WriteLine("No results collected."); return 1; }

    var durationSec = globalSw.Elapsed.TotalSeconds;
    var actualRps = allSorted.Count / durationSec;

    Console.WriteLine();
    Console.WriteLine("=== LOAD TEST RESULTS ===");
    Console.WriteLine($"  Duration:     {durationSec:F1}s");
    Console.WriteLine($"  Total:        {allSorted.Count} requests ({Volatile.Read(ref totalErrors)} errors)");
    Console.WriteLine($"  Actual RPS:   {actualRps:F1} (target: {targetRps})");
    Console.WriteLine($"  Mean:         {allSorted.Average():F1}ms");
    Console.WriteLine($"  Median:       {Percentile(allSorted, 0.50):F1}ms");
    Console.WriteLine($"  P95:          {Percentile(allSorted, 0.95):F1}ms");
    Console.WriteLine($"  P99:          {Percentile(allSorted, 0.99):F1}ms");
    Console.WriteLine($"  Min:          {allSorted[0]:F1}ms");
    Console.WriteLine($"  Max:          {allSorted[^1]:F1}ms");

    // Write per-second CSV
    Directory.CreateDirectory(outputDir);
    var ts = DateTime.UtcNow.ToString("yyyy-MM-dd_HHmmss");
    var labelPart = string.IsNullOrEmpty(label) ? "" : $"_{label}";
    var csvPath = Path.Combine(outputDir, $"loadtest_{ts}{labelPart}.csv");

    await using var csvWriter = new StreamWriter(csvPath, false, Encoding.UTF8);
    await csvWriter.WriteLineAsync("second,requests,errors,mean_ms,median_ms,p95_ms,p99_ms,min_ms,max_ms");

    foreach (var sec in secondBuckets.Keys.OrderBy(k => k))
    {
        var bucket = secondBuckets[sec];
        if (bucket.Timings.Count == 0) continue;
        var sorted = bucket.Timings.OrderBy(t => t).ToList();
        await csvWriter.WriteLineAsync(string.Join(",",
            sec, sorted.Count, Volatile.Read(ref bucket.Errors),
            Fmt(sorted.Average()), Fmt(Percentile(sorted, 0.50)),
            Fmt(Percentile(sorted, 0.95)), Fmt(Percentile(sorted, 0.99)),
            Fmt(sorted[0]), Fmt(sorted[^1])));
    }

    // Also write summary CSV (one row) for cross-run comparison
    var summaryCsvPath = Path.Combine(outputDir, $"loadtest_summary_{ts}{labelPart}.csv");
    await using var summaryWriter = new StreamWriter(summaryCsvPath, false, Encoding.UTF8);
    await summaryWriter.WriteLineAsync("timestamp,label,test_case_id,target_rps,actual_rps,total_requests," +
        "total_errors,duration_s,mean_ms,median_ms,p95_ms,p99_ms,min_ms,max_ms,std_dev_ms");
    await summaryWriter.WriteLineAsync(string.Join(",",
        DateTime.UtcNow.ToString("o"), CsvEscape(label), testCase.TestCaseId,
        targetRps, Fmt(actualRps), allSorted.Count, Volatile.Read(ref totalErrors),
        Fmt(durationSec), Fmt(allSorted.Average()), Fmt(Percentile(allSorted, 0.50)),
        Fmt(Percentile(allSorted, 0.95)), Fmt(Percentile(allSorted, 0.99)),
        Fmt(allSorted[0]), Fmt(allSorted[^1]), Fmt(StdDev(allSorted))));

    Console.WriteLine($"\nPer-second CSV: {csvPath}");
    Console.WriteLine($"Summary CSV:    {summaryCsvPath}");

    return 0;
}

// ============================================================
// Shared helpers
// ============================================================

static List<BenchmarkCase> LoadCases(string dbPath, int top)
{
    var connStr = $"Data Source={dbPath};Mode=ReadOnly";
    using var conn = new SqliteConnection(connStr);
    conn.Open();

    var cases = conn.Query<BenchmarkCase>("""
        SELECT l.test_case_id AS TestCaseId, l.rank_position AS Rank, l.mean_ms AS LeaderboardMeanMs,
               tc.to_address AS ToAddress, tc.calldata AS Calldata, tc.gas_limit AS GasLimit,
               tc.value AS Value, tc.block_number AS BlockNumber, tc.from_address AS FromAddress,
               tc.use_multicall AS UseMulticall, tc.multicall_targets_json AS MulticallTargetsJson
        FROM leaderboard l JOIN test_cases tc ON tc.id = l.test_case_id
        ORDER BY l.mean_ms DESC LIMIT @Top;
    """, new { Top = top }).AsList();

    if (cases.Count == 0)
    {
        cases = conn.Query<BenchmarkCase>("""
            SELECT id AS TestCaseId, 0 AS Rank, fitness AS LeaderboardMeanMs,
                   to_address AS ToAddress, calldata AS Calldata, gas_limit AS GasLimit,
                   value AS Value, block_number AS BlockNumber, from_address AS FromAddress,
                   use_multicall AS UseMulticall, multicall_targets_json AS MulticallTargetsJson
            FROM test_cases WHERE fitness > 0
            ORDER BY fitness DESC LIMIT @Top;
        """, new { Top = top }).AsList();

        for (int i = 0; i < cases.Count; i++)
            cases[i].Rank = i + 1;
    }

    return cases;
}

static async Task<(double timeMs, bool isError)> CallRpcAsync(HttpClient client, string body)
{
    var sw = Stopwatch.StartNew();
    try
    {
        var content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        using var response = await client.PostAsync("", content);
        var responseBody = await response.Content.ReadAsStringAsync();
        sw.Stop();
        using var doc = JsonDocument.Parse(responseBody);
        var hasError = doc.RootElement.TryGetProperty("error", out _);
        return (sw.Elapsed.TotalMilliseconds, hasError);
    }
    catch
    {
        sw.Stop();
        return (sw.Elapsed.TotalMilliseconds, true);
    }
}

static List<double> TrimIqr(List<double> sorted)
{
    if (sorted.Count < 4) return sorted;
    var q1 = Percentile(sorted, 0.25);
    var q3 = Percentile(sorted, 0.75);
    var iqr = q3 - q1;
    return sorted.Where(v => v >= q1 - 1.5 * iqr && v <= q3 + 1.5 * iqr).ToList();
}

static double Percentile(List<double> sorted, double p)
{
    if (sorted.Count == 0) return 0;
    var idx = (sorted.Count - 1) * p;
    var lower = (int)Math.Floor(idx);
    var upper = (int)Math.Ceiling(idx);
    if (lower == upper) return sorted[lower];
    return sorted[lower] + (sorted[upper] - sorted[lower]) * (idx - lower);
}

static double StdDev(List<double> values)
{
    if (values.Count < 2) return 0;
    var avg = values.Average();
    return Math.Sqrt(values.Sum(v => (v - avg) * (v - avg)) / (values.Count - 1));
}

static string? GetArg(string[] args, string name)
{
    for (int i = 0; i < args.Length - 1; i++)
        if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    return null;
}

static string? FindDb()
{
    var candidates = new[]
    {
        "ethcallchaos.db",
        Path.Combine("..", "..", "src", "EthCallChaos", "ethcallchaos.db"),
        Path.Combine("..", "src", "EthCallChaos", "ethcallchaos.db"),
    };
    foreach (var c in candidates)
        if (File.Exists(c)) return Path.GetFullPath(c);
    return null;
}

static string CsvEscape(string value)
{
    if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
        return $"\"{value.Replace("\"", "\"\"")}\"";
    return value;
}

static string Fmt(double v) => v.ToString("F2", CultureInfo.InvariantCulture);

static void PrintBenchmarkSummary(List<BenchmarkResult> results)
{
    Console.WriteLine(string.Format("{0,-6}{1,-10}{2,10}{3,10}{4,10}{5,14}{6,10}",
        "Rank", "ID", "Mean", "Median", "P99", "Leaderboard", "Delta"));
    Console.WriteLine(new string('-', 70));
    foreach (var r in results)
    {
        var delta = r.MeanMs - r.LeaderboardMeanMs;
        var sign = delta >= 0 ? "+" : "";
        Console.WriteLine(string.Format("{0,-6}{1,-10}{2,10}{3,10}{4,10}{5,14}{6,10}",
            "#" + r.Rank, r.TestCaseId,
            $"{r.MeanMs:F1}ms", $"{r.MedianMs:F1}ms", $"{r.P99Ms:F1}ms",
            $"{r.LeaderboardMeanMs:F1}ms", $"{sign}{delta:F1}ms"));
    }
}

// ============================================================
// Types
// ============================================================

class SecondBucket
{
    public ConcurrentBag<double> Timings = new();
    public int Errors;
}

class BenchmarkCase
{
    public long TestCaseId { get; set; }
    public int Rank { get; set; }
    public double LeaderboardMeanMs { get; set; }
    public string ToAddress { get; set; } = "";
    public string Calldata { get; set; } = "0x";
    public long GasLimit { get; set; }
    public string Value { get; set; } = "0x0";
    public string BlockNumber { get; set; } = "latest";
    public string FromAddress { get; set; } = "0x0000000000000000000000000000000000000000";
    public bool UseMulticall { get; set; }
    public string? MulticallTargetsJson { get; set; }

    public string GetEffectiveTo() =>
        UseMulticall ? "0xcA11bde05977b3631167028862bE2a173976CA11" : ToAddress;

    public string GetFullCalldata()
    {
        if (!UseMulticall || string.IsNullOrEmpty(MulticallTargetsJson))
            return Calldata;
        var subcalls = JsonSerializer.Deserialize<List<SubCall>>(MulticallTargetsJson);
        if (subcalls is null || subcalls.Count == 0) return Calldata;
        return EncodeAggregate3(subcalls);
    }

    public string BuildRpcBody()
    {
        return JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "eth_call",
            @params = new object[]
            {
                new Dictionary<string, string>
                {
                    ["from"] = FromAddress,
                    ["to"] = GetEffectiveTo(),
                    ["gas"] = $"0x{GasLimit:x}",
                    ["data"] = GetFullCalldata()
                },
                "latest"
            },
            id = 1
        });
    }

    static string EncodeAggregate3(List<SubCall> calls)
    {
        const string selector = "0x82ad56cb";
        var sb = new StringBuilder();
        sb.Append((32).ToString("x64"));
        sb.Append(calls.Count.ToString("x64"));
        var headSize = calls.Count * 32;
        var currentTailOffset = headSize;
        var encodedCalls = new List<string>();
        foreach (var call in calls)
        {
            sb.Append(currentTailOffset.ToString("x64"));
            var encoded = EncodeSingleCall(call);
            encodedCalls.Add(encoded);
            currentTailOffset += encoded.Length / 2;
        }
        foreach (var encoded in encodedCalls) sb.Append(encoded);
        return selector + sb.ToString();
    }

    static string EncodeSingleCall(SubCall call)
    {
        var sb = new StringBuilder();
        var addr = call.Target.StartsWith("0x") ? call.Target[2..] : call.Target;
        sb.Append(addr.PadLeft(64, '0'));
        sb.Append(call.AllowFailure
            ? "0000000000000000000000000000000000000000000000000000000000000001"
            : "0000000000000000000000000000000000000000000000000000000000000000");
        var calldataHex = call.Calldata.StartsWith("0x") ? call.Calldata[2..] : call.Calldata;
        var calldataBytes = calldataHex.Length / 2;
        sb.Append((96).ToString("x64"));
        sb.Append(calldataBytes.ToString("x64"));
        sb.Append(calldataHex);
        var padding = (32 - calldataBytes % 32) % 32;
        sb.Append(new string('0', padding * 2));
        return sb.ToString();
    }
}

class SubCall
{
    public string Target { get; set; } = "";
    public string Calldata { get; set; } = "0x";
    public bool AllowFailure { get; set; }
}

class BenchmarkResult
{
    public long TestCaseId { get; set; }
    public int Rank { get; set; }
    public string ToAddress { get; set; } = "";
    public long GasLimit { get; set; }
    public string BlockNumber { get; set; } = "";
    public int CalldataLength { get; set; }
    public bool UseMulticall { get; set; }
    public double LeaderboardMeanMs { get; set; }
    public double MeanMs { get; set; }
    public double TrimmedMeanMs { get; set; }
    public double MedianMs { get; set; }
    public double P95Ms { get; set; }
    public double P99Ms { get; set; }
    public double MinMs { get; set; }
    public double MaxMs { get; set; }
    public double StdDevMs { get; set; }
    public int ErrorCount { get; set; }
    public int Runs { get; set; }
}
