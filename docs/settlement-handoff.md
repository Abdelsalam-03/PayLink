# Integration settlement import and Part 4 handoff

## Contract in this checkout

Integration implements the existing `ImportSettlementCommand`, `SettlementImportResult`, `GetSettlementQuery`, `SettlementPage`, and `SettlementReadyV1` contracts. Reconciliation remains a registration stub, so its owner still needs to review the consumer behavior below. No public contract shape changed.

Part 4 calls `IBillerIntegrationApi.ImportSettlementAsync` with the configured biller ID, Cairo business day, logical source reference `daily`, and correlation ID. Integration selects that biller's configured base URL and downloads `GET /v1/settlements/{yyyy-MM-dd}` using `PayLink:Integration:Billers:<biller>:SettlementToken`. The source reference is never treated as a URL. Configure the same token in the mock as `<Provider>__SettlementToken`; its default `local-mock-settlement-token` is only a local fixture value. The download and checksum/row validation complete before the database transaction starts.

The provider returns UTF-8 JSON schema version 1 with `fileId`, `cairoDay`, UTC window, `closed`, declared `rowCount`, and rows. The `X-Content-SHA256` header must match the exact response bytes. A row has `rowId`, original `paymentRef`, two-decimal EGP `amount`, `status` (`CONFIRMED` or `REFUSED_FINAL`), and `providerReceivedAtUtc` within the declared window. Duplicate source row IDs or payment references, invalid money/status/time, wrong day, or a bad checksum reject the whole file. `IsVerified` means this configured mock source, checksum, and all supplied rows passed validation. `IsComplete` additionally requires `closed`, a matching row count, and the complete Africa/Cairo day window. A valid partial export is stored with `IsComplete=false`.

Identity is `(BillerId, CairoDay, provider fileId)`. Reimporting the same bytes returns the existing `ImportId` without another event. Different bytes under that identity return `IdempotencyConflict`; a correction must use a new provider file ID. An inserted import and its normalized rows are immutable in Integration's schema. Its `SettlementReadyV1` is enqueued in the same transaction. A missing row, including in a complete file, does not create refusal evidence: execution might have arrived late or fallen on an adjacent provider day.

Part 4 receives this producer event after commit, then reads every page with `GetSettlementQuery(ImportId, new PageRequest(limit, cursor))`. Rows are ordered by `SourceRowId` and the cursor advances within that immutable import. The read returns the same checksum, `IsVerified`, `IsComplete`, period, receipt time, and row count in every page. Use a limit from 1 to 100. The event is a trigger, not a substitute for reading the rows:

```json
{
  "Metadata": {
    "EventId": "11111111-1111-1111-1111-111111111111",
    "EventType": "SettlementReadyV1",
    "SchemaVersion": 1,
    "Producer": "integration",
    "CorrelationId": "nightly-2026-12-09-ec",
    "AggregateReference": "11111111111111111111111111111111"
  },
  "Payload": {
    "ImportId": "11111111-1111-1111-1111-111111111111",
    "BillerId": "7af5e413-6407-4125-b701-d44f427b4f70",
    "CairoDay": "2026-12-09",
    "Checksum": "<64 lowercase hex characters from the downloaded file>",
    "IsComplete": true,
    "ReceivedAtUtc": "2026-12-10T00:00:00Z"
  }
}
```

`EventId` is the committed import ID; the real envelope also has `OccurredAtUtc`. Part 4 should deduplicate by event ID/import ID and compare the immutable file with Payments' settlement view at one explicit cutoff. A partial file can produce diagnostics, but absence must remain inconclusive. Adjacent-day matching and any manual resolution use Payments' existing public contracts. Reconciliation owns discrepancy reports and must never change payment state or post money.

## HC7 fixture

Set `<Provider>__SettlementFixture=HC7Mismatch` on any of the three mocks and request 2026-12-09. The returned complete file contains:

```json
{
  "rowId": "EC-HC7-ROW-001",
  "paymentRef": "PL-HC7-REFUNDED-001",
  "amount": "350.00",
  "currency": "EGP",
  "status": "CONFIRMED",
  "providerReceivedAtUtc": "2026-12-09T10:00:00.0000000Z"
}
```

The row ID prefix is `AQ` or `TU` for those mocks. Part 4 should pair this with a Payments `SettlementPaymentView` for the same reference and principal whose status is `Failed` or `Refunded`. Expected result: `OutcomeMismatch`, visible to support, with no automatic transition or recharge. Payments currently has no runnable implementation to create that counter-record, so the combined HC7 report remains a Part 4/Part 2 integration check.

## Reproduce and evidence

After `dotnet build PayLink.slnx --no-restore`, run these from the repository root:

```powershell
& .\tests\Fixtures\Settlement\Run-MockFeed.ps1 -Provider electroco
& .\tests\Fixtures\Settlement\Run-MockFeed.ps1 -Provider aquaco -Port 58402
& .\tests\Fixtures\Settlement\Run-MockFeed.ps1 -Provider topupnet -Port 58403
& .\tests\Fixtures\Settlement\Run-MockFeed.ps1 -Provider electroco -Closed $false -Port 58404
dotnet test .\tests\Modules\PayLink.Integration.Module.Tests\PayLink.Integration.Module.Tests.csproj --filter 'FullyQualifiedName~Settlement'
```

The four HTTP probes returned 200, one HC7 row each, and matching SHA-256 headers; the fourth returned `closed=False`. The parser tests passed for complete, incomplete, bad checksum, and duplicate row identity. The PostgreSQL test covers valid import, immutable replay, conflicting content, an incomplete import, pagination, and one outbox event per committed import. It was **skipped locally** because `PAYLINK_TEST_POSTGRES` is unset and no PostgreSQL server is available. Run it with a disposable PostgreSQL 17 `CREATEDB` role before claiming database or end-to-end evidence.

## Review needed from Part 4

Confirm that the consumer uses `ImportId` as its deduplication key, reads all pages against the event checksum, and treats `IsComplete=false` and any absent reference as inconclusive. Confirm the Payments cutoff and adjacent-day comparison rule with Part 2. The current Reconciliation module contains no consumer implementation, so this document is the exact proposed handoff, not teammate sign-off.
