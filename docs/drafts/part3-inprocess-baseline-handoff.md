# Part 3 in-process baseline before ElectroCo v2

Checked on `feature/biller-platform` on 2026-12-13. The reviewed ElectroCo v1 work is already in this branch: `fc8e489` (red inquiry test), `a371c66` (runnable mock), and `826e3f7` (adapter). `826e3f7` is an ancestor of the current HEAD, `1292ea5`. The current working tree contains the uncommitted HC8 test biller and verification scripts described below. The ElectroCo v1 adapter, mock `Program.cs`, and public Integration contracts have no working-tree diff. No ElectroCo v2 change has been made.

## Requirement-to-test results

| Item | Test or probe and observed result | Evidence level | Remaining owner dependency |
| --- | --- | --- | --- |
| Startup, OpenAPI | `Run-HostSmoke.ps1`: API `/health` 200, `/health/live` 200, `/health/ready` 503 without PostgreSQL, `/openapi/v1.json` 200 with 11 paths including Catalog and the TopUpNet callback. | Real API process, no database | A PostgreSQL-backed readiness 200 and business API flow need the full stack. |
| Three mocks, configuration, health | `Run-LocalProbe.ps1`: ElectroCo, AquaCo, TopUpNet each returned `/health` 200 normally; each returned 503 in its own `Unavailable` mode while the other two remained 200. The corresponding adapter inquiry probe passed in all four modes. In each outage, both healthy providers handled 30/30 requests. | Three real local HTTP mocks and Integration adapters; no API or database | Lead must agree on shared Compose/host configuration for a single full-stack run. |
| HC2, 12-second ElectroCo | `ElectroCoTimeoutTests`: passed. A controlled 12-second handler exceeded the configured 10-second execution timeout, returned non-authoritative `Unknown` with `INITIAL_TIMEOUT`, and observed one execution send. Recovery timeline PostgreSQL tests were skipped. | Component with controlled HTTP handler | Payments and Accounts & Wallet are registration stubs. They must show processing response, full hold retention, and final status resolution. PostgreSQL 17 must run the durable claim/scheduler tests. |
| HC3, AquaCo refusal | `Run-HC3Aqua.ps1`: live mock inquiry returned `AQ-INV-520`; execution and same-reference status returned `AQ-102`. `AquaCoAdapterTests` passed, including authoritative mapping only for matching amount/reference. | Real mock plus adapter component tests | Payments must show Failed then Refunded and one hold release; Notifications must show one failure intent. PostgreSQL-backed dispatch test skipped. |
| HC6, duplicate TopUpNet callback | `TopUpNetCallbackEndpointTests`: two authentic deliveries both returned HTTP 204; the second produced the duplicate log. Authentication tests also passed. The PostgreSQL concurrency/rollback tests were skipped. | Real HTTP endpoint with fake acceptance handler | PostgreSQL must prove one committed evidence/outbox event; Payments, Wallet, and Notifications must prove one completion, capture, commission, and channel intent. |
| HC7, mismatched settlement | All three `Run-MockFeed.ps1` probes returned HTTP 200, one `CONFIRMED` row for `PL-HC7-REFUNDED-001`, `closed=True`, and a correct `X-Content-SHA256`. `SettlementFileParserTests` passed; PostgreSQL import test skipped. | Three real mock feeds plus parser component | Payments must provide a Failed/Refunded counter-record; Reconciliation must produce the visible `OutcomeMismatch` report without money or state changes. |
| HC8, add mock biller | `Run-HC8TestCo.ps1`: one live TestCo test passed. Integration selected its adapter through configuration, queried health/inquiry, executed `42.50 EGP`, and queried confirmed status with the same reference. Diff changes Integration registration/config/adapter/isolation, new TestCo mock/test, solution entry, and the three existing mock Dockerfiles; no other production module or public contract changed. | Real local mock and direct Integration adapter, no database | Catalog registration and a durable transaction-bound execution through the full API need PostgreSQL and the owner path. |

The HC2, HC3, HC6, and HC7 focused component command passed **20/20** tests. The full `dotnet test PayLink.slnx --no-build` run passed all available tests with **48 passed and 18 skipped** in the Integration module; PostgreSQL-dependent tests were among the skips. `dotnet format PayLink.slnx --verify-no-changes --no-restore` passed. `dotnet build PayLink.slnx --no-restore` passed with zero warnings and errors.

## Commands used

From the repository root, after `dotnet restore PayLink.slnx` and `dotnet build PayLink.slnx --no-restore`:

```powershell
& .\tests\Fixtures\Run-HostSmoke.ps1 -Port 58432
& .\tests\Fixtures\Isolation\Run-LocalProbe.ps1 -BasePort 58451
& .\tests\Fixtures\Run-HC3Aqua.ps1 -Port 58471
& .\tests\Fixtures\Settlement\Run-MockFeed.ps1 -Provider electroco -Port 58481
& .\tests\Fixtures\Settlement\Run-MockFeed.ps1 -Provider aquaco -Port 58482
& .\tests\Fixtures\Settlement\Run-MockFeed.ps1 -Provider topupnet -Port 58483
& .\tests\Fixtures\Run-HC8TestCo.ps1 -Port 58423
dotnet test tests/Modules/PayLink.Integration.Module.Tests/PayLink.Integration.Module.Tests.csproj --no-build --filter 'FullyQualifiedName~ElectroCoTimeoutTests|FullyQualifiedName~TopUpNetCallbackEndpointTests|FullyQualifiedName~AquaCoAdapterTests|FullyQualifiedName~SettlementFileParserTests'
dotnet test PayLink.slnx --no-build
dotnet format PayLink.slnx --verify-no-changes --no-restore
```

The local isolation metrics are in `artifacts/nfr3/*-metrics.txt` and show request, send, circuit, queue, latency, and final waiting counts per biller. These are local 30-request probes, not the full NFR-3 workload. In every mode, final waiting was zero. The mock startup and test scripts are rerunnable from the repository root.

The HC8 file diff is `PayLink.slnx`; `src/Modules/Integration/ModuleRegistration.cs`; `src/Modules/Integration/Infrastructure/{BillerAdapterRegistry,BillerIsolationPolicy,TestCoAdapter,TestCoConfiguration}.cs`; `mocks/TestCo/{PayLink.Mock.TestCo.csproj,Program.cs,Dockerfile}`; `tests/Modules/PayLink.Integration.Module.Tests/Hc8TestCoTests.cs`; and `tests/Fixtures/Run-HC8TestCo.ps1`. The solution entry includes the new mock in normal builds. Separately, the existing ElectroCo, AquaCo, and TopUpNet Dockerfiles gained the missing copy of the already-linked `MockSettlementFeed.cs`. Their image builds still need a working Docker engine for verification. No `src/Modules` directory other than Integration and no public `Contracts` file changed.

## Fixtures and handoff

- HC3: [`hc3-refusal.json`](../../tests/Fixtures/AquaCo/hc3-refusal.json) and [`aquaco-hc3-handoff.md`](aquaco-hc3-handoff.md). Use `AquaCo__Scenario=AboveBill`, account `00004127`, invoice `AQ-INV-520`, attempted `150.00 EGP`, current due `125.00 EGP`, and original reference `PL-AQ-HC3-0001`. `AQ-102` is the agreed authoritative non-execution evidence; the Payments and Notifications assertions are in the handoff.
- HC7: [`settlement-handoff.md`](../settlement-handoff.md). Use `<Provider>__SettlementFixture=HC7Mismatch`, Cairo day `2026-12-09`, and payment reference `PL-HC7-REFUNDED-001`. Pair the provider's `CONFIRMED 350.00 EGP` row with a Payments Failed/Refunded view. The expected Part 4 result is a support-visible mismatch, with no automatic recharge or terminal transition.
- HC6: [`TopUpNetCallbackEndpointTests.cs`](../../tests/Modules/PayLink.Integration.Module.Tests/TopUpNetCallbackEndpointTests.cs) proves HTTP acknowledgment and duplicate logging. [`TopUpNetCallbackPostgresTests.cs`](../../tests/Modules/PayLink.Integration.Module.Tests/TopUpNetCallbackPostgresTests.cs) defines the pending database proof for one logical outcome under concurrent deliveries and rollback.
- HC2: [`ElectroCoTimeoutTests.cs`](../../tests/Modules/PayLink.Integration.Module.Tests/ElectroCoTimeoutTests.cs) proves timeout mapping and one send with a controlled handler. [`part-3-recovery-handoff.md`](part-3-recovery-handoff.md) names the pending transaction/scheduler and Payments/Wallet assertions.

## Full-stack gate for the lead and neighboring owners

This checkout has no accessible PostgreSQL 17 server: `PAYLINK_TEST_POSTGRES` is unset and Docker Desktop has no `docker_engine` pipe. The existing [`compose.yaml`](../../compose.yaml) defines only API and PostgreSQL, with no three mock services or provider URLs. I left shared Compose and host configuration untouched pending coordination with the lead. Payments, Accounts & Wallet, and Reconciliation currently register no implementation, so a full financial HC2/HC6/HC7 result cannot be claimed from this checkout. The local mock probes validate their own processes and Integration adapters; they do not substitute for those owner flows.

For the next coordinated run, the lead should supply a disposable PostgreSQL 17 instance and approved Compose/host wiring for the three mock URLs and callback secret. Parts 1/2 should run HC2 with the wallet hold and status recovery, HC3 with refund/notification, and HC6 with capture/commission/notification. Part 4 should pair the HC7 row with its Payments counter-record and publish the discrepancy report. After those checks, keep the v1 commit as the reviewed baseline and make ElectroCo v2 a separate change.
