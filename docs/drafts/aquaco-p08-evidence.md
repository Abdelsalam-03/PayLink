# AquaCo Part 3 verification

## Provider mapping

| AquaCo wire field or code | PayLink value | Authority |
| --- | --- | --- |
| `InvoiceNo`, `DueAmount`, `Currency=EGP` | Inquiry `BillReference`, exact `Money` | Inquiry only |
| `ClientTxnId` | Original `PaymentReference` for send and status | Must match the claim |
| `AQ-000` with matching `PaidAmount` and `ProviderTxnId` | `Confirmed`, provider reference | Definitive |
| `AQ-102` with matching `AttemptedAmount` and no provider transaction | `Refused`, `ABOVE_BILL_AMOUNT` | Definitive under the mock's persistent reference fence |
| `AQ-404` for a known attempt | `Unknown`, `REFERENCE_NOT_FOUND` | Inconclusive |
| Unexpected code, fault, malformed XML, transport error, timeout, amount or reference mismatch | `Unknown` | Inconclusive |

SOAP 1.1 names, actions, field parsing, and size/DTD limits are private to
[`AquaCoAdapter`](../../src/Modules/Integration/Infrastructure/AquaCoAdapter.cs).
The public Integration contracts did not change. AquaCo execution is selected after
the existing unique claim and committed `started` fence in
[`BillerExecutionApi`](../../src/Modules/Integration/Application/BillerExecutionApi.cs).

## Observed checks

- `dotnet restore PayLink.slnx`: passed.
- `dotnet build PayLink.slnx --no-restore -m:1`: passed with zero warnings/errors
  after the last code change.
- `dotnet test PayLink.slnx --no-build -m:1` with disposable PostgreSQL 17:
  passed the 50 tests that existed at that point: 4 architecture, 3 shared
  infrastructure, 1 host, 9 Catalog, 33 Integration. Empty neighboring module
  test projects reported no available tests. The later duplicate-biller guard and
  its test passed in the focused 34-test Integration run. The final malformed
  inquiry XML mapping passed the 14-test AquaCo adapter run.
- The first parallel solution test run had one shared infrastructure connection
  timeout while Docker and multiple testhosts loaded PostgreSQL. The same three
  shared infrastructure tests passed alone, then all tests passed sequentially.
- `dotnet format PayLink.slnx --verify-no-changes --no-restore` and `git diff --check`:
  passed after the final change.
- `docker buildx build --builder desktop-linux --load -f mocks/AquaCo/Dockerfile
  -t paylink-aquaco:p08 .`: passed. The disposable container ran with
  `AquaCo__Scenario=AboveBill` and the default 3000 ms delay.
- [`Smoke.ps1`](../../tests/Fixtures/AquaCo/Smoke.ps1) passed inquiry, payment,
  status, and changed-request conflict. Warm observed times were 3.16, 3.01,
  and 3.01 seconds. A later warm run measured 3.57, 3.01, and 3.01 seconds.
  The first cold request after container starts took 9.6 seconds and after a
  restart took 14.67 seconds under host load. The status and refusal persisted
  across restart. The changed amount on the same reference returned HTTP 409.
- Temporary AquaCo and PostgreSQL containers were removed after verification.

The exact HC3 inputs and the Payments/Notifications assertions are in the
[`HC3 handoff`](aquaco-hc3-handoff.md). Their T4 money and notification behavior
cannot be tested end to end until those owners implement their modules.
