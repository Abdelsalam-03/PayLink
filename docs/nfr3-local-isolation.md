# NFR-3 local biller isolation evidence

## Reproduce

From the repository root on Windows with .NET 10 installed:

```powershell
dotnet restore PayLink.slnx
& .\tests\Fixtures\Isolation\Run-LocalProbe.ps1
```

The script builds the solution, starts the three real mock processes on loopback ports 58331–58333, runs four identical inquiry workloads, and stops the processes. Set `-BasePort` to another unused consecutive range if needed. Each run creates fresh mock data. `none` is healthy; the other runs set exactly one of `ElectroCo__FaultMode`, `AquaCo__FaultMode`, or `TopUpNet__FaultMode` to `Unavailable`. The mocks return HTTP 503 while faulted. `FaultMode=Delay` and `FaultDelayMilliseconds` (default 12000, maximum 60000) are also supported by each mock for timeout experiments. AquaCo's ordinary delay is set to 50 ms in this local probe to keep the short component run practical; the full NFR run must use its normal 2–4 second profile.

The script runs this test once per mode and writes its terminal output to `artifacts/nfr3/<mode>.txt` and its metrics to `artifacts/nfr3/<mode>-metrics.txt` (local, ignored by Git):

To reproduce one outage independently, use the corresponding command:

```powershell
& .\tests\Fixtures\Isolation\Run-LocalProbe.ps1 -Modes none
& .\tests\Fixtures\Isolation\Run-LocalProbe.ps1 -Modes electroco
& .\tests\Fixtures\Isolation\Run-LocalProbe.ps1 -Modes aquaco
& .\tests\Fixtures\Isolation\Run-LocalProbe.ps1 -Modes topupnet
```

```powershell
dotnet test .\tests\Modules\PayLink.Integration.Module.Tests\PayLink.Integration.Module.Tests.csproj --no-build --filter 'FullyQualifiedName~Local_mock_outage_probe' --logger 'console;verbosity=normal'
```

For each mode, the probe sends 30 concurrent valid inquiries to each biller after one warmup inquiry. Integration uses per-biller concurrency 4, queue limit 64, queue wait 5 seconds, provider attempt timeout 2 seconds, two attempts for inquiry, circuit threshold 3, and circuit break 30 seconds. All four modes passed locally on 13 December 2026. Latencies are end-to-end component inquiry times, including Integration queueing and retry. `peak wait` is the largest sampled Integration waiter count, and `end wait` was zero in every row. These are sample results, not performance targets.

| Fault mode | Biller | Success / requests | p50 / p95 ms | Peak wait | Sends / retries | Circuit / queue rejects |
|---|---|---:|---:|---:|---:|---:|
| none | ElectroCo | 30 / 30 | 45.1 / 55.4 | 14 | 30 / 0 | 0 / 0 |
| none | AquaCo | 30 / 30 | 256.2 / 514.2 | 26 | 30 / 0 | 0 / 0 |
| none | TopUpNet | 30 / 30 | 17.3 / 21.1 | 26 | 30 / 0 | 0 / 0 |
| ElectroCo | ElectroCo | 0 / 30 | 0.1 / 27.4 | 0 | 4 / 0 | 26 / 0 |
| ElectroCo | AquaCo | 30 / 30 | 256.8 / 529.1 | 26 | 30 / 0 | 0 / 0 |
| ElectroCo | TopUpNet | 30 / 30 | 10.0 / 12.8 | 26 | 30 / 0 | 0 / 0 |
| AquaCo | ElectroCo | 30 / 30 | 11.4 / 20.2 | 3 | 30 / 0 | 0 / 0 |
| AquaCo | AquaCo | 0 / 30 | 0.3 / 6.6 | 0 | 4 / 0 | 26 / 0 |
| AquaCo | TopUpNet | 30 / 30 | 13.2 / 16.5 | 26 | 30 / 0 | 0 / 0 |
| TopUpNet | ElectroCo | 30 / 30 | 18.4 / 21.5 | 22 | 30 / 0 | 0 / 0 |
| TopUpNet | AquaCo | 30 / 30 | 251.6 / 493.8 | 26 | 30 / 0 | 0 / 0 |
| TopUpNet | TopUpNet | 0 / 30 | 7.3 / 8.5 | 25 | 4 / 0 | 26 / 0 |

No healthy-biller inquiry failed in the three outage runs (180 / 180 healthy inquiries succeeded), and there were zero healthy-biller circuit or queue rejections. The failed-biller circuit rejected 26 of its 30 requests in each run. The probe also checks `GetAvailabilityAsync`: only the faulted biller reports unavailable after the circuit opens. These measurements support local Integration isolation; they do not establish that payments complete or that NFR-3 is met end to end.

## Implementation and payment admission

`BillerIsolationHandler` applies a separate bounded permit pool, waiting queue, attempt timeout and circuit to each typed provider client. Only requests marked inquiry or status may be retried after transient transport failure, HTTP 408, or HTTP 5xx. Execution remains one attempt; an execution timeout stays ambiguous and is resolved through the existing durable status recovery path. A circuit rejection or full queue is mapped by the adapters to the existing canonical unavailable/unknown outcome as appropriate. Configuration lives under `PayLink:Integration:Billers:<biller>:Isolation`; defaults are concurrency 512, queue 512, queue wait 1000 ms, threshold 5, break 30000 ms, read attempts 2, retry delay 50 ms. The provider timeout remains the existing per-biller `TimeoutMilliseconds` (10 seconds by default).

Payments should call `IBillerIntegrationApi.GetAvailabilityAsync` before admitting a new payment and creating its hold/dispatch claim. When it returns `Unavailable`, reject the new request with the established biller-unavailable response and do not create a hold. This is an advisory precheck: a biller can fail after admission, so the durable claim and Unknown/status recovery rules remain authoritative. The current Payments module has no real confirmation call site to wire this seam into yet.

## Full NFR-3 run still required

Run the documented healthy baseline and one-biller-at-a-time outage through the real payment confirmation API with Payments, Wallet, PostgreSQL 17, dispatch, callbacks and recovery available. Use the same valid workload mix and arrival rate in each run, fund the accounts, retain normal provider latency profiles, and record per-biller admitted/completed/failed/pending counts, confirmation latency, Integration queue and Unknown backlog age, and any payment failure attributable to a different biller's outage. Repeat for SMS and broker outages as required by the architecture quality plan. This local component probe cannot measure those payment-level outcomes or the separate sustained 100 completed payments per second performance target.
