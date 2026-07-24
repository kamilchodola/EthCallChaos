# Generating a corpus (headless "generate" mode)

EthCallChaos normally runs as an always-on service, evolving an eth_call corpus
indefinitely. **Generate mode** runs the same evolution stack but *bounded* — for
a fixed wall-clock time and/or generation count — then writes a compacted copy of
the corpus and exits, so CI can produce a publishable DB artifact.

## Enabling it

Generate mode is off by default (the service behaves exactly as before). Turn it on
with configuration / environment variables:

| Key | Env var | Meaning |
|---|---|---|
| `Generate:Enabled` | `Generate__Enabled` | `true` to bound the run and exit when the budget is hit. |
| `Generate:DurationSeconds` | `Generate__DurationSeconds` | Wall-clock budget in seconds (`0` = ignore). |
| `Generate:TargetGenerations` | `Generate__TargetGenerations` | Stop after N generations (`0` = ignore). |
| `Generate:BackupPath` | `Generate__BackupPath` | If set, `VACUUM INTO` a compacted copy here on stop (the artifact). |

The run stops when **either** budget is reached (whichever comes first). With both `0`
and `Enabled=true` it logs a warning and keeps running (nothing to enforce).

The evolved data is written continuously to the SQLite DB (`ConnectionStrings:Sqlite`),
so completed generations are always durable; `BackupPath` just produces a clean,
compacted single-file copy for publishing.

Example (evolve for one hour against a node, write a compacted corpus):

```bash
Generate__Enabled=true \
Generate__DurationSeconds=3600 \
Generate__BackupPath=./out/ethcallchaos.db \
ConnectionStrings__Sqlite="Data Source=./work/ethcallchaos.db" \
Rpc__NodeUrl=http://<node>:8545 \
Validation__MinMeanThresholdMs=1 \
dotnet run --project src/EthCallChaos -c Release
```

## CI: producing a release corpus

[`.github/workflows/generate-corpus.yml`](../.github/workflows/generate-corpus.yml)
runs generate mode on a **self-hosted** runner (label `ethcallchaos-generate`) and
publishes the corpus as a GitHub Release asset named `ethcallchaos.db` — the same
asset name consumers (e.g. Nethermind's rpc-bench workflow) already pull.

Dispatch it with the target `rpc_url` and a `duration_minutes` budget. It optionally
**seeds from the latest published corpus** (`seed_from_release`) so each run extends
the previous one rather than starting from scratch. Pin `rpc_url` to a fixed-head
node for a reproducible corpus (a moving tip makes timing-based cases decay).
