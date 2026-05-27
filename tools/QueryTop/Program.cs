using Microsoft.Data.Sqlite;

SQLitePCL.Batteries.Init();
using var conn = new SqliteConnection(@"Data Source=C:\Users\kamil\source\repos\EthCallChaos\src\EthCallChaos\ethcallchaos.db");
conn.Open();

// First: show discovered contracts
Console.WriteLine("=== TOP DISCOVERED CONTRACTS ===");
using var dcCmd = conn.CreateCommand();
dcCmd.CommandText = "SELECT address, max_gas_used, times_seen, best_probe_time_ms, score, known_selectors, discovered_by FROM discovered_contracts ORDER BY score DESC LIMIT 10;";
using var dcReader = dcCmd.ExecuteReader();
while (dcReader.Read())
{
    var addr = dcReader.GetString(0);
    var gas = dcReader.GetInt64(1);
    var seen = dcReader.GetInt32(2);
    var probeMs = dcReader.IsDBNull(3) ? 0 : dcReader.GetDouble(3);
    var score = dcReader.GetDouble(4);
    var selectors = dcReader.IsDBNull(5) ? "" : dcReader.GetString(5);
    var by = dcReader.GetString(6);
    Console.WriteLine($"  {addr} | score={score:F1} | gas={gas} | probeMs={probeMs:F0} | seen={seen}x | by={by}");
    if (!string.IsNullOrEmpty(selectors)) Console.WriteLine($"    selectors: {selectors}");
}
dcReader.Close();

Console.WriteLine($"\nTotal discovered: {new SqliteCommand("SELECT COUNT(*) FROM discovered_contracts;", conn).ExecuteScalar()}");
Console.WriteLine();

Console.WriteLine("=== TOP 10 TEST CASES BY FITNESS ===");
using var cmd = conn.CreateCommand();
cmd.CommandText = """
    SELECT
        tc.to_address,
        tc.calldata,
        tc.gas_limit,
        tc.value,
        tc.block_number,
        tc.from_address,
        tc.fitness,
        tc.origin,
        tc.use_multicall
    FROM test_cases tc
    WHERE tc.id IN (12588, 1240, 9128, 33607, 28178)
    ORDER BY tc.fitness DESC;
""";

using var reader = cmd.ExecuteReader();
int rank = 1;
while (reader.Read())
{
    var toAddr = reader.GetString(0);
    var data = reader.GetString(1);
    var gas = reader.GetInt64(2);
    var value = reader.GetString(3);
    var block = reader.GetString(4);
    var fromAddr = reader.GetString(5);
    var fitness = reader.GetDouble(6);
    var origin = reader.GetString(7);
    var multicall = reader.GetInt32(8);

    var effectiveTo = multicall == 1 ? "0xcA11bde05977b3631167028862bE2a173976CA11" : toAddr;
    var gasHex = "0x" + gas.ToString("x");

    Console.WriteLine($"# #{rank} — {fitness:F1}ms | origin: {origin} | to: {effectiveTo}");
    Console.WriteLine();
    Console.Write("curl -s -X POST http://172.232.171.28:8545 ");
    Console.Write("-H \"Content-Type: application/json\" ");
    Console.Write("-d '{\"jsonrpc\":\"2.0\",\"method\":\"eth_call\",\"params\":[{");
    Console.Write($"\"from\":\"{fromAddr}\",");
    Console.Write($"\"to\":\"{effectiveTo}\",");
    Console.Write($"\"gas\":\"{gasHex}\",");
    Console.Write($"\"data\":\"{data}\"");
    Console.Write($"}},\"latest\"],\"id\":1}}'");
    Console.WriteLine();
    Console.WriteLine();
    rank++;
}
