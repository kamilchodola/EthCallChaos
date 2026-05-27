using Microsoft.Data.Sqlite;
using Dapper;

namespace EthCallChaos.Database;

public static class DbInitializer
{
    public static string Initialize(string connectionString)
    {
        using var connection = new SqliteConnection(connectionString);
        connection.Open();

        // Performance and durability PRAGMAs
        connection.Execute("PRAGMA journal_mode = WAL;");
        connection.Execute("PRAGMA synchronous = NORMAL;");
        connection.Execute("PRAGMA cache_size = -32000;");
        connection.Execute("PRAGMA mmap_size = 268435456;");
        connection.Execute("PRAGMA auto_vacuum = INCREMENTAL;");
        connection.Execute("PRAGMA busy_timeout = 5000;");
        connection.Execute("PRAGMA temp_store = MEMORY;");

        connection.Execute("""
            CREATE TABLE IF NOT EXISTS generations (
                id              INTEGER PRIMARY KEY AUTOINCREMENT,
                generation_number INTEGER NOT NULL,
                population_size INTEGER NOT NULL,
                best_response_time_ms REAL,
                avg_response_time_ms  REAL,
                p99_response_time_ms  REAL,
                status          TEXT NOT NULL DEFAULT 'running',
                started_at      TEXT NOT NULL,
                completed_at    TEXT
            );
        """);

        connection.Execute("""
            CREATE TABLE IF NOT EXISTS test_cases (
                id                    INTEGER PRIMARY KEY AUTOINCREMENT,
                generation_id         INTEGER NOT NULL,
                to_address            TEXT NOT NULL,
                calldata              TEXT NOT NULL DEFAULT '0x',
                gas_limit             INTEGER NOT NULL DEFAULT 30000000,
                value                 TEXT NOT NULL DEFAULT '0x0',
                block_number          TEXT NOT NULL DEFAULT 'latest',
                from_address          TEXT NOT NULL DEFAULT '0x0000000000000000000000000000000000000000',
                origin                TEXT NOT NULL DEFAULT 'random',
                parent_id1            INTEGER,
                parent_id2            INTEGER,
                use_multicall         INTEGER NOT NULL DEFAULT 0,
                multicall_targets_json TEXT,
                fitness               REAL NOT NULL DEFAULT 0.0,
                created_at            TEXT NOT NULL,
                FOREIGN KEY (generation_id) REFERENCES generations(id)
            );
        """);

        connection.Execute("""
            CREATE TABLE IF NOT EXISTS execution_results (
                id                  INTEGER PRIMARY KEY AUTOINCREMENT,
                test_case_id        INTEGER NOT NULL,
                response_time_ms    REAL NOT NULL,
                is_error            INTEGER NOT NULL DEFAULT 0,
                error_message       TEXT,
                response_size_bytes INTEGER,
                executed_at         TEXT NOT NULL,
                FOREIGN KEY (test_case_id) REFERENCES test_cases(id)
            );
        """);

        connection.Execute("""
            CREATE TABLE IF NOT EXISTS validation_results (
                id                       INTEGER PRIMARY KEY AUTOINCREMENT,
                test_case_id             INTEGER NOT NULL,
                run_count                INTEGER NOT NULL,
                mean_ms                  REAL NOT NULL,
                median_ms                REAL NOT NULL,
                std_dev_ms               REAL NOT NULL,
                min_ms                   REAL NOT NULL,
                max_ms                   REAL NOT NULL,
                p95_ms                   REAL NOT NULL,
                p99_ms                   REAL NOT NULL,
                coefficient_of_variation REAL NOT NULL,
                error_rate               REAL NOT NULL,
                is_confirmed_slow        INTEGER NOT NULL DEFAULT 0,
                validated_at             TEXT NOT NULL,
                FOREIGN KEY (test_case_id) REFERENCES test_cases(id)
            );
        """);

        connection.Execute("""
            CREATE TABLE IF NOT EXISTS leaderboard (
                id                INTEGER PRIMARY KEY AUTOINCREMENT,
                test_case_id      INTEGER NOT NULL,
                validation_id     INTEGER NOT NULL,
                rank_position     INTEGER NOT NULL,
                mean_ms           REAL NOT NULL,
                median_ms         REAL NOT NULL,
                p99_ms            REAL NOT NULL,
                std_dev_ms        REAL NOT NULL,
                to_address        TEXT NOT NULL,
                calldata_preview  TEXT NOT NULL,
                gas_limit         INTEGER NOT NULL,
                generation_number INTEGER NOT NULL,
                first_seen_at     TEXT NOT NULL,
                last_validated_at TEXT NOT NULL,
                times_validated   INTEGER NOT NULL DEFAULT 1,
                FOREIGN KEY (test_case_id) REFERENCES test_cases(id),
                FOREIGN KEY (validation_id) REFERENCES validation_results(id)
            );
        """);

        connection.Execute("""
            CREATE TABLE IF NOT EXISTS discovered_contracts (
                id                INTEGER PRIMARY KEY AUTOINCREMENT,
                address           TEXT NOT NULL UNIQUE,
                code_size         INTEGER NOT NULL DEFAULT 0,
                max_gas_used      INTEGER NOT NULL DEFAULT 0,
                times_seen        INTEGER NOT NULL DEFAULT 1,
                discovered_by     TEXT NOT NULL DEFAULT '',
                known_selectors   TEXT,
                best_probe_time_ms REAL,
                probe_count       INTEGER NOT NULL DEFAULT 0,
                score             REAL NOT NULL DEFAULT 0.0,
                discovered_at     TEXT NOT NULL,
                last_seen_at      TEXT NOT NULL
            );
        """);

        connection.Execute("""
            CREATE TABLE IF NOT EXISTS run_metadata (
                key   TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
        """);

        // Indexes for common query patterns
        connection.Execute("CREATE INDEX IF NOT EXISTS idx_test_cases_generation_id ON test_cases(generation_id);");
        connection.Execute("CREATE INDEX IF NOT EXISTS idx_test_cases_fitness ON test_cases(fitness DESC);");
        connection.Execute("CREATE INDEX IF NOT EXISTS idx_test_cases_created_at ON test_cases(created_at);");

        connection.Execute("CREATE INDEX IF NOT EXISTS idx_execution_results_test_case_id ON execution_results(test_case_id);");
        connection.Execute("CREATE INDEX IF NOT EXISTS idx_execution_results_executed_at ON execution_results(executed_at);");
        connection.Execute("CREATE INDEX IF NOT EXISTS idx_execution_results_response_time ON execution_results(response_time_ms DESC);");

        connection.Execute("CREATE INDEX IF NOT EXISTS idx_validation_results_test_case_id ON validation_results(test_case_id);");
        connection.Execute("CREATE INDEX IF NOT EXISTS idx_validation_results_mean_ms ON validation_results(mean_ms DESC);");

        connection.Execute("CREATE INDEX IF NOT EXISTS idx_leaderboard_rank ON leaderboard(rank_position);");
        connection.Execute("CREATE INDEX IF NOT EXISTS idx_leaderboard_mean ON leaderboard(mean_ms DESC);");
        connection.Execute("CREATE INDEX IF NOT EXISTS idx_leaderboard_test_case ON leaderboard(test_case_id);");

        connection.Execute("CREATE INDEX IF NOT EXISTS idx_generations_number ON generations(generation_number);");
        connection.Execute("CREATE INDEX IF NOT EXISTS idx_generations_status ON generations(status);");

        connection.Execute("CREATE INDEX IF NOT EXISTS idx_discovered_contracts_score ON discovered_contracts(score DESC);");
        connection.Execute("CREATE INDEX IF NOT EXISTS idx_discovered_contracts_address ON discovered_contracts(address);");

        // Seed initial run_metadata
        connection.Execute("""
            INSERT OR IGNORE INTO run_metadata (key, value) VALUES
                ('run_started_at', @now),
                ('total_generations', '0'),
                ('total_test_cases', '0'),
                ('total_executions', '0'),
                ('best_fitness_ever', '0'),
                ('current_generation', '0'),
                ('status', 'initialized');
        """, new { now = DateTime.UtcNow.ToString("o") });

        return connectionString;
    }
}
