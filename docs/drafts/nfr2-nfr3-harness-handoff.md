# NFR-2 and NFR-3 full-stack harness handoff

The harness is [`tests/Performance/PayLink.NfrHarness`](../../tests/Performance/PayLink.NfrHarness). This checkout has no runnable Payments or Accounts & Wallet implementation: both module registrations return `services` unchanged, the API maps no payment confirmation route, and Compose has only API and PostgreSQL. Therefore no actual completed-payment throughput was measured here. The local Integration inquiry isolation results in [`docs/nfr3-local-isolation.md`](../nfr3-local-isolation.md) remain component evidence only.

## Payments and Wallet owner inputs required

1. Provide the implemented inquiry and confirmation HTTP routes, request/response JSON shapes, quote and payment-reference JSON pointers, and test identity/authentication setup. Fill [`owner-template.json`](../../tests/Performance/owner-template.json) with the real routes, configured service IDs, and input schemas. The template strings are intentionally rejected by the runner.
2. Provision **fictional** verified/basic test accounts through the real Accounts & Wallet setup with sufficient spendable funds. Export [`accounts.example.jsonl`](../../tests/Performance/accounts.example.jsonl)'s schema to a local ignored `artifacts/nfr2/accounts.jsonl` file with one account ID, test-only bearer token, tier and actual opening available EGP per row. Record the database snapshot ID. No account or token from a person belongs in this fixture. The runner assigns accounts deterministically, checks each planned account's cumulative upper-bound spend and a four-use rolling-minute cap, then sends the normal authenticated inquiry/confirmation workflow. At 140 arrivals/second, this cap needs at least **2,100 workload accounts plus one separate preflight account**; each must be funded for all of its planned payments. A changed quote or admission rejection is recorded as a failure; no business rule is bypassed. Use a fresh equivalent snapshot for each comparison run.
3. Supply a read-only PostgreSQL 17 query over committed Payments state or transition history, joined to the committed Wallet journal and Audit records. It must filter by the runner's idempotency-key prefix (`runKey`) so payments whose HTTP response was lost are still included. Output one JSON object for **every payment in the run**, including unresolved and failed payments, using the fields in [`completion.example.jsonl`](../../tests/Performance/completion.example.jsonl): `runKey`, `idempotencyKey`, `paymentReference`, `biller`, `status`, `confirmedAtUtc`, `completedAtUtc`, `ledgerCommitted`, `auditCommitted`, `heldEgp`, `observedAtUtc`. Use UTC timestamps and one consistent database snapshot taken after drain. `completedAtUtc` is null for a payment that never reached `Completed`. A Completed row with missing ledger/audit proof or a nonzero remaining hold is invalid and fails the target. The runner's `-PREFLIGHT` operation is excluded from measurement. Do not export outbox enqueue time, provider acceptance time, or notification delivery as completion time. The query's table names depend on the Payments implementation and cannot be filled in this checkout.
4. Wire TopUpNet's mock callback URL and test secret to the actual API, and record the callback delay. Confirm that workers, outbox/inbox delivery and PostgreSQL are running before the mixed profile. Provide a supportable readout of API/worker CPU, memory, connection pool, Integration queue depth, and pending age during warm-up, measurement and drain.

## Exact commands after the owner inputs are ready

Use a disposable PostgreSQL 17 instance. Record `SELECT current_setting('server_version_num')`, .NET version, OS, CPU/RAM, Git SHA, mock settings, callback delay, worker/connection-pool settings and database snapshot ID in the profile's `stackDescription` or an adjacent run note. Start the real API, workers, and all three mocks. ElectroCo normally answers in under one second; AquaCo uses its ordinary 2–4 second delay; TopUpNet uses a recorded 120-second callback delay for the provided profile. The mock fault mode is a deployment setting: set exactly one `<Provider>__FaultMode=Unavailable` for an outage run, with the other two healthy. The `faultedBiller` field records that setting; it does not change the running mock.

```powershell
dotnet restore PayLink.slnx
dotnet build PayLink.slnx --no-restore
dotnet run --project tests/Performance/PayLink.NfrHarness/PayLink.NfrHarness.csproj --no-build -- selftest
& .\tests\Performance\Make-Profiles.ps1 -Template .\tests\Performance\owner-template.json -OutputDirectory .\artifacts\nfr2\profiles -ArrivalRate 140 -CallbackDelaySeconds 120
```

Fill the generated profiles with the owner routes, service IDs and funding bounds. The generator emits `live.json` (70% ElectroCo, 30% AquaCo), `mixed.json` (50% ElectroCo, 25% AquaCo, 25% TopUpNet), and an identically weighted `isolation-healthy.json` plus one outage profile per biller. Live warms for 30 seconds; mixed and isolation warm for 180 seconds, at least 30 seconds beyond the configured callback delay. Every profile then measures **60 consecutive seconds** at 140 scheduled arrivals per second and drains for at least 300 seconds. `MaxInFlight=1024` bounds the generator; any generator rejection invalidates the performance result. The traffic mix, seed, account identity/tier/funds fingerprint and per-biller planned counts are recorded so healthy and outage runs can be compared. The fingerprint excludes bearer tokens so they may rotate between equivalent snapshots.

With matching, freshly funded account snapshots and the approved full stack running, use the same command shape for each profile:

```powershell
dotnet run --project tests/Performance/PayLink.NfrHarness/PayLink.NfrHarness.csproj --no-build -- run --config artifacts/nfr2/profiles/live.json --accounts artifacts/nfr2/accounts.jsonl --output artifacts/nfr2/live
dotnet run --project tests/Performance/PayLink.NfrHarness/PayLink.NfrHarness.csproj --no-build -- run --config artifacts/nfr2/profiles/mixed.json --accounts artifacts/nfr2/accounts.jsonl --output artifacts/nfr2/mixed
dotnet run --project tests/Performance/PayLink.NfrHarness/PayLink.NfrHarness.csproj --no-build -- run --config artifacts/nfr2/profiles/isolation-healthy.json --accounts artifacts/nfr2/accounts.jsonl --output artifacts/nfr2/isolation-healthy
```

Repeat the isolation command with `isolation-electroco.json`, `isolation-aquaco.json`, and `isolation-topupnet.json`, restarting only the named mock in `Unavailable` mode and restoring the same database snapshot before each run. Run `isolation-healthy` with all three healthy. Record actual start/stop commands and mock health responses beside each run.

For each run, the owner query should export one JSON line per payment, including unresolved and failed payments, for example with `psql` and a reviewed `owner-completions.sql` using the run key as a parameter:

```powershell
$runKey = (Get-Content artifacts/nfr2/live/run.json -Raw | ConvertFrom-Json).runKey
& psql $env:PAYLINK_BENCH_POSTGRES -X -A -t -v ON_ERROR_STOP=1 -v run_key=$runKey -f .\artifacts\nfr2\owner-completions.sql > .\artifacts\nfr2\live\completions.jsonl
if ($LASTEXITCODE -ne 0) { throw 'Completion export failed.' }
dotnet run --project tests/Performance/PayLink.NfrHarness/PayLink.NfrHarness.csproj --no-build -- analyze --run artifacts/nfr2/live/run.json --completions artifacts/nfr2/live/completions.jsonl --output artifacts/nfr2/live/report.json
```

Use the same export and analyze command with each run directory. Then compare the matching healthy/outage reports:

```powershell
dotnet run --project tests/Performance/PayLink.NfrHarness/PayLink.NfrHarness.csproj --no-build -- compare --healthy artifacts/nfr2/isolation-healthy/report.json --outage artifacts/nfr2/isolation-electroco/report.json --output artifacts/nfr2/isolation-electroco/compare.json
```

Repeat `compare` for AquaCo and TopUpNet. It rejects different account identity/tier/funds fingerprints, seeds, arrival rates, durations, or per-biller planned counts. It reports healthy-biller HTTP failures, completions, latency and payments not completed by drain per biller. Zero observed healthy-biller HTTP failures supports the NFR-3 isolation claim; any nonzero count needs owner investigation before attribution. Also inspect each run's Integration queue/backlog and the post-load drain. The harness never changes payment admission or notification behavior.

## How the metric is counted

`run.json` fixes the UTC half-open measurement interval `[measureStartUtc, measureEndUtc)`. The analyzer reads only the owner export, requires `status=Completed` and committed ledger/audit proof with no remaining hold, and keeps one row per original payment reference. For each qualifying row it computes `floor((completedAtUtc - measureStartUtc).TotalSeconds)` and increments that one bucket. If the window begins at `10:14:00Z`, the example completion at `10:14:23.450Z` increments bucket 23 once; a repeated row for the same reference adds nothing. A completion exactly at `10:15:00Z` is outside the 60-second window. NFR-2 passes only if **each** of the 60 buckets has at least 100 unique committed completions, no invalid completion rows exist and the generator rejected no scheduled arrivals. The report also records per-biller totals, confirmation-to-completion p50/p95/p99, confirmation HTTP admission p50/p95/p99, request failures, post-drain payment states, held EGP and the oldest pending age. Notification delivery is excluded from the completion metric.

`selftest` is a synthetic component check: it exercises two HTTP workflow templates with a fake handler, then verifies 60 buckets of 100 unique sample rows, duplicate suppression, a missing bucket and a missing-ledger rejection. Its printed 100-per-second sample is **not** a PayLink throughput measurement. In this checkout the generated owner template was rejected before traffic because the Payments routes and service IDs are placeholders, which is the expected preflight behavior.
