# ElectroCo v2 mock wire contract and change evidence

This is the explicit mock-specific v2 contract used for the instructor's change request. The brief requires renamed fields, piaster amounts, and signed requests but does not define their exact wire names or signing bytes. No separate team-approved v2 protocol decision was found in this checkout; review these choices with the team before describing them as agreed. The v1 baseline is `a371c66` (mock) and `826e3f7` (Integration adapter). Current production selection uses `PayLink:Integration:Billers:electroco:ApiVersion=2`; omitted or `1` selects the preserved v1 adapter. v2 requires `SigningKey` from configuration, never checked into production settings.

| v1 | v2 | Meaning |
| --- | --- | --- |
| `GET /v1/bills/{meterNumber}` | `GET /v2/invoices/{meterNumber}` | Inquiry by the same zero-preserving meter string |
| `billRef` | `invoiceId` | Canonical `BillReference` |
| `amount: "352.50"` | `duePiasters: 35250` | Inquiry principal, exact integer piasters |
| `POST /v1/payments` | `POST /v2/charges` | One execution for the original reference |
| `paymentRef`, `billRef`, `amount` | `clientTxnId`, `invoiceId`, `chargePiasters` | Original reference, bill, exact integer piasters |
| `GET /v1/payments/{paymentRef}` | `GET /v2/charges/{clientTxnId}` | Status lookup by original reference |
| `status: PAID` | `state: SETTLED` | Matching final success |
| `status: REFUSED_FINAL`, `reasonCode` | `state: REJECTED_FINAL`, `declineCode` | Matching fenced refusal |
| `receiptRef` | `providerTxnId` | Provider receipt/reference |

Every v2 ElectroCo HTTP request is signed, including `/health` and the existing `/v1/settlements/{day}` export. The settlement file format and its Bearer credential stay as previously agreed; v2 adds a signature to that request. The mock rejects missing or invalid signatures with HTTP 401 and does not serve v1 bill/payment routes in v2 mode.

The request headers are `X-ElectroCo-Timestamp` (canonical Unix seconds) and `X-ElectroCo-Signature` (64 lowercase hex characters). Compute SHA-256 over the exact outgoing body bytes, or the empty byte sequence for GET. UTF-8 encode these four lines joined by LF, with no trailing LF:

```text
UPPERCASE_HTTP_METHOD
PATH_AND_QUERY
TIMESTAMP
LOWERCASE_HEX_SHA256_BODY
```

The signature is lowercase hex HMAC-SHA256 of those bytes using the configured UTF-8 `SigningKey`. The mock checks the digest in constant time and accepts timestamps within five minutes of its clock. The test fixture key is `local-electroco-v2-fixture-key`; it is only for local tests. For `POST /v2/charges` with timestamp `1797501600` and body `{"clientTxnId":"PL-EX-0001","invoiceId":"EC-BILL-2047","chargePiasters":35250,"currency":"EGP"}`, the expected signature is `6d72314ae9fc01979e7c9dff2b391d58bb8d338d6ea7c3c584792fa0e8bc54d5`.

The request body carries a JSON integer, not a quoted decimal. Integration converts canonical `Money(352.50m)` to `35250` without rounding and reverses it on inquiry/status. Values with a nonzero fraction of a piaster, zero or negative execution amounts, and values above signed 64-bit integer piasters are rejected. A response must match the original payment reference and expected principal before it can provide terminal evidence. An inconclusive response still maps to `Unknown`; execution is never retried.

## Reproduction

```powershell
dotnet restore PayLink.slnx
dotnet build PayLink.slnx --no-restore
dotnet test tests/Modules/PayLink.Integration.Module.Tests/PayLink.Integration.Module.Tests.csproj --no-build --filter 'FullyQualifiedName~ElectroCoV2AmountTests|FullyQualifiedName~ElectroCoV2AdapterTests'
& .\tests\Fixtures\Run-ElectroCoV2.ps1 -Port 58491
dotnet test PayLink.slnx --no-build
dotnet format PayLink.slnx --verify-no-changes --no-restore
```

The live script sets only test credentials, starts the v2 mock, exercises signed health, inquiry, execution, status, and settlement download, and checks unsigned/bad signatures and invalid amounts. The old v1 tests and TestCo protocol reuse remain separate compatibility checks. The database-backed Payments/Wallet flow remains outside this wire change.

## Changed paths against `77a7045`

| Group | Paths |
| --- | --- |
| Production Integration | `src/Modules/Integration/Infrastructure/ElectroCoV1Configuration.cs`, `ElectroCoV2Amount.cs`, `ElectroCoV2Signer.cs`, `ElectroCoV2Adapter.cs`, `BillerAdapterRegistry.cs`, `SettlementDownloader.cs`; `src/Modules/Integration/ModuleRegistration.cs` |
| Mock | `mocks/ElectroCo/Program.cs`, `WireMessages.cs`, `MockV2Signature.cs` |
| Tests and fixture | `tests/Modules/PayLink.Integration.Module.Tests/ElectroCoV2AmountTests.cs`, `ElectroCoV2AdapterTests.cs`, `ElectroCoV2LiveTests.cs`; `tests/Fixtures/Run-ElectroCoV2.ps1` |
| Documentation | `docs/drafts/electroco-v2-wire-contract.md` |

The current worktree has no v2 production change in another module and no public `Contracts` change. The separate v1 adapter still serves `ApiVersion=1` and TestCo. The v2 path was added on top of committed in-process baseline `77a7045`, which already contains the reviewed v1 work.

## Observed checks

- `dotnet restore PayLink.slnx`: passed.
- `dotnet build PayLink.slnx --no-restore`: passed with zero warnings and errors.
- Focused v2 amount, serialization, signer, status, and configuration tests: 14 passed.
- Focused preserved ElectroCo v1 tests: 15 passed.
- Live v2 mock script: 1 passed. It exercised signed health, inquiry, execution, status and settlement download, plus rejection of unsigned/bad signatures and fractional/negative amounts.
- Live TestCo v1 compatibility script: 1 passed.
- `dotnet test PayLink.slnx --no-build`: passed; Integration module 62 passed, 19 skipped. PostgreSQL-dependent tests and the optional live scripts are among the skips in this general run.
- `dotnet format PayLink.slnx --verify-no-changes --no-restore`: passed.
