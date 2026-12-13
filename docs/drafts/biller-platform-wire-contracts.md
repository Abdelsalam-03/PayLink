# PayLink Part 3 Biller and Settlement Wire Contracts

**Review draft for Parts 2 and 4.** The student brief fixes the three biller behaviors, the 10-second initial execution timeout, and the 1, 5, and 15 minute status checks for Unknown payments. This draft proposes the mock paths, fields, codes, quote behavior, callback authentication, and settlement format. The PayLink callback route and C# contract names come from the repository. The samples use synthetic references and customer inputs.

[Part 3 handoff](../../Phase%202%20handoff/WORK-DISTRIBUTION.md) · [Contract manifest](../../Phase%202%20handoff/CONTRACT-MANIFEST.md) · [Payment and recovery rules](../architecture/docs/architecture/README.md) · [Communication and API routes](../architecture/docs/architecture/communication.md)

## Shared rules

- **Original payment reference.** Payments creates an opaque *PaymentReference*. Integration sends it unchanged, and the provider echoes it in execution results, status results, callbacks, and settlement rows. Status queries use that reference. The inquiry bill or quote reference and the provider's own transaction reference are separate identifiers. A provider transaction reference supplements the original reference.
- **Principal.** All three v1 mocks use EGP major units. Proposed wire amounts are invariant decimal strings with two fractional digits, such as "350.00". Preserve leading zeros in meter, account, and mobile identifiers. Parse to C# decimal and Money. Compare principal and currency with the stored execution request. The customer may pay 352.50 EGP including a fee while the provider receives a 350.00 EGP principal.
- **Matching.** Integration checks the configured provider/service, exact original reference, amount and currency, and any already-bound provider transaction reference. Proposed terminal payloads include principal and currency. A valid status or callback can supply the first provider transaction reference even when the execution reply was lost. PayLink never derives the original reference or actor from provider metadata.
- **Execution.** Payments and Integration share the transaction that creates the unique execution claim and records the dispatch handoff (T2). The fresh claimant may send once after commit. Recovered or ambiguous claims go through status recovery. As a mock guard, each provider binds the first execution request to the original reference. An identical repeat receives the current result, which can progress from accepted to final. Changed execution fields cause a conflict. An explicit final refusal requires a durable provider record that prevents that same reference from executing later.
- **Capabilities.** Proposed capabilities are inquiry and status for all three configured mocks, with asynchronous callback mode only for TopUpNet. TopUpNet inquiry is a side-effect-free quote for a caller-selected amount. This keeps the existing inquiry flow and required BillReference while Part 2 confirms the input shape. Integration owns the provider URLs, credentials, and format mapping.

[Execution command](../../src/Modules/Integration/Contracts/Commands/BillerCommands.cs) · [Execution API](../../src/Modules/Integration/Contracts/Interfaces/IBillerExecutionApi.cs) · [Canonical biller DTOs](../../src/Modules/Integration/Contracts/DTOs/BillerDtos.cs)

## ElectroCo v1

REST/JSON over HTTP. Meter inquiry and normal execution respond in under one second. Use the same operation and committed result for the HC2 fixture that delays the response to 12 seconds. The mock should be able to persist success before delaying its reply, so a status lookup can demonstrate recovery after PayLink times out.

```http
GET /v1/bills/0012345678
Accept: application/json

200 OK
Content-Type: application/json

{"billRef":"EC-BILL-2047","amount":"350.00","currency":"EGP"}
```

```http
POST /v1/payments
Content-Type: application/json

{"paymentRef":"PL-EX-0001","billRef":"EC-BILL-2047","amount":"350.00","currency":"EGP"}

200 OK
Content-Type: application/json

{"paymentRef":"PL-EX-0001","receiptRef":"EC-R-812","status":"PAID","amount":"350.00","currency":"EGP"}
```

```http
GET /v1/payments/PL-EX-0001
Accept: application/json

200 OK
Content-Type: application/json

{"paymentRef":"PL-EX-0001","receiptRef":"EC-R-812","status":"PAID","amount":"350.00","currency":"EGP"}
```

Status lookup may return 404 and a body such as {"paymentRef":"PL-EX-0001","status":"NOT_FOUND"} before the provider can confirm the reference. A recorded refusal returns status "REFUSED_FINAL", the original reference, attempted amount/currency, and a provider reason. Proposed execution HTTP status is 422 for a documented final business refusal and 200 for that outcome on a later status read. HTTP status is transport information. The known outcome and matching payload determine authority.

**Mapping.** billRef → BillerInquiryResult.BillReference, amount/currency → Money, receiptRef → OutcomeEvidence.ExternalReference. PAID maps to Confirmed with authority after the matching checks. The later v2 request signing and piaster conversion receive their own change after the v1 baseline is committed.

## AquaCo

SOAP 1.1-style XML over HTTP. Send an HTTP POST to /soap with Content-Type: text/xml; charset=utf-8. Use the quoted SOAPAction values "urn:paylink:aquaco:v1/GetBill", "urn:paylink:aquaco:v1/PayBill", and "urn:paylink:aquaco:v1/GetPaymentStatus" respectively. All six bodies below use the same SOAP and AquaCo namespaces. Normal responses take 2–4 seconds. Business outcomes use HTTP 200 with a coded result; a generic SOAP fault is inconclusive for execution or status.

### Inquiry

```xml
<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:a="urn:paylink:aquaco:v1">
  <s:Body><a:GetBill><a:AccountNo>00004127</a:AccountNo></a:GetBill></s:Body>
</s:Envelope>
```

```xml
<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:a="urn:paylink:aquaco:v1">
  <s:Body><a:GetBillResponse>
    <a:InvoiceNo>AQ-INV-520</a:InvoiceNo><a:DueAmount>150.00</a:DueAmount><a:Currency>EGP</a:Currency>
  </a:GetBillResponse></s:Body>
</s:Envelope>
```

### Execution with an above-bill refusal

```xml
<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:a="urn:paylink:aquaco:v1">
  <s:Body><a:PayBill>
    <a:ClientTxnId>PL-EX-0002</a:ClientTxnId><a:InvoiceNo>AQ-INV-520</a:InvoiceNo>
    <a:PaymentAmount>150.00</a:PaymentAmount><a:Currency>EGP</a:Currency>
  </a:PayBill></s:Body>
</s:Envelope>
```

```xml
<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:a="urn:paylink:aquaco:v1">
  <s:Body><a:PayBillResponse>
    <a:ClientTxnId>PL-EX-0002</a:ClientTxnId><a:ResultCode>AQ-102</a:ResultCode>
    <a:AttemptedAmount>150.00</a:AttemptedAmount><a:Currency>EGP</a:Currency>
  </a:PayBillResponse></s:Body>
</s:Envelope>
```

HC3 can model a bill whose due amount dropped from 150.00 EGP at inquiry to 125.00 EGP before execution. PayLink's held principal remains 150.00 EGP. AquaCo's final refusal echoes the attempted amount; the bill's new due amount is a different value.

### Status of the same reference

```xml
<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:a="urn:paylink:aquaco:v1">
  <s:Body><a:GetPaymentStatus><a:ClientTxnId>PL-EX-0002</a:ClientTxnId></a:GetPaymentStatus></s:Body>
</s:Envelope>
```

```xml
<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:a="urn:paylink:aquaco:v1">
  <s:Body><a:GetPaymentStatusResponse>
    <a:ClientTxnId>PL-EX-0002</a:ClientTxnId><a:ResultCode>AQ-102</a:ResultCode>
    <a:AttemptedAmount>150.00</a:AttemptedAmount><a:Currency>EGP</a:Currency>
  </a:GetPaymentStatusResponse></s:Body>
</s:Envelope>
```

**Mapping.** InvoiceNo → BillReference, DueAmount/Currency → inquiry Money, ClientTxnId → original PaymentReference. Proposed AQ-000 means paid and carries ProviderTxnId, PaidAmount, and Currency. AQ-102 is final refusal before collection and maps to Refused with reason ABOVE_BILL_AMOUNT and authority, provided the provider records and fences the reference. AQ-404 means temporarily missing. An unknown result code or an unmatched payload carries no terminal authority.

## TopUpNet

REST/JSON. The first execution response acknowledges acceptance. The mock sends a final success or failure several minutes later. Test fixtures may use shorter configurable delays.

### Inquiry, execution, and status

```http
POST /v1/quotes
Content-Type: application/json

{"mobile":"01000000000","amount":"100.00","currency":"EGP"}

200 OK
Content-Type: application/json

{"quoteRef":"TU-Q-901","amount":"100.00","currency":"EGP","expiresAtUtc":"2026-12-09T12:10:00Z"}
```

```http
POST /v1/topups
Content-Type: application/json

{"clientRef":"PL-EX-0003","quoteRef":"TU-Q-901","mobile":"01000000000","amount":"100.00","currency":"EGP"}

202 Accepted
Content-Type: application/json

{"clientRef":"PL-EX-0003","providerRef":"TU-TX-714","status":"accepted","amount":"100.00","currency":"EGP"}
```

```http
GET /v1/topups/PL-EX-0003
Accept: application/json

200 OK
Content-Type: application/json

{"clientRef":"PL-EX-0003","providerRef":"TU-TX-714","status":"success","amount":"100.00","currency":"EGP"}
```

Status can return "accepted" while processing and 404 with "not_found" while the original reference is temporarily missing. A recorded final "failed" result carries "failureCode":"FINAL_NO_TOPUP" and the attempted principal. The quote expiry shown is an example value. Its actual duration is configurable and subject to the quote policy.

### Callback to PayLink

```http
POST /api/v1/callbacks/topupnet
Content-Type: application/json
X-TopUpNet-Timestamp: <Unix seconds at delivery>
X-TopUpNet-Signature: <64 lowercase hex characters>

{"eventId":"TU-EVT-3105","clientRef":"PL-EX-0003","providerRef":"TU-TX-714","status":"success","amount":"100.00","currency":"EGP"}

204 No Content
```

A failure callback uses status "failed" with "failureCode":"FINAL_NO_TOPUP" for a recorded final refusal. The same callback event ID is used for retries of one body. Different observations use different event IDs.

- **Authenticate before normalization.** For the mock, use a separately configured TopUpNet secret and HMAC-SHA256. The signed bytes are UTF-8 of the timestamp header's canonical Unix-seconds digits, then one LF byte, then the exact raw UTF-8 request body. Verify the decoded digest with a constant-time comparison and accept server clock skew within five minutes in either direction. Each retry signs the identical body with a fresh timestamp. Use the configured callback route and HTTPS outside the local mock network.
- **Deduplicate by provider identity.** Use a unique Integration record for (BillerId, provider eventId) plus a SHA-256 digest of the raw body. Same ID and digest return 204 and log a duplicate, including after concurrent delivery or restart. An authenticated reused ID with different content returns 409 and is audited. Report failed authentication as 401, malformed input as 400, and an authenticated but unmatched payment, provider, or amount as 422. Keep raw signatures, secrets, and customer input out of telemetry.
- **Commit before ACK.** Validate against the persisted execution request, then store the receipt, normalized evidence and outbox event in one transaction. Return 204 after commit. A transient persistence failure returns 503 so TopUpNet can retry. Use the original correlation from the claim. The existing internal callback port takes only OutcomeEvidence. Carry the provider event ID and body digest through a private command or an extended internal port so the write can deduplicate and enqueue atomically.

**Mapping.** quoteRef → BillReference, clientRef → PaymentReference, providerRef → ExternalReference. The initial accepted result maps to Accepted with IsAuthoritative false and a DispatchStatus of AcceptedPendingConfirmation. A matching final success or fenced refusal maps to authoritative Confirmed or Refused. Callback and status observations can describe the same logical result. Payments applies the result once.

[Callback boundary](../../src/Modules/Integration/Contracts/CallbackAcceptance.cs) · [Integration events](../../src/Modules/Integration/Contracts/Events/BillerEvents.cs)

## Outcome and timing rules

**P10 implementation note:** Integration now persists the separate TopUpNet confirmation deadline job together with the accepted observation. At expiry it emits `CONFIRMATION_DEADLINE` as inconclusive evidence. Payments remains responsible for the `Unknown` transition, retaining the hold, and calling `ScheduleStatusQueriesAsync` in T5. This supersedes the tentative assignment of deadline-job persistence to Payments in the timing proposal below; see [the recovery handoff](part-3-recovery-handoff.md).

| Observation | Canonical outcome | IsAuthoritative | Consequence |
| --- | --- | --- | --- |
| ElectroCo PAID, AquaCo AQ-000, or TopUpNet success, with matching terminal evidence | Confirmed | true | Payments may capture once. |
| ElectroCo REFUSED_FINAL, AquaCo AQ-102, or TopUpNet FINAL_NO_TOPUP, with a matching recorded refusal that prevents later execution | Refused | true | Payments may process definitive failure and release once. |
| TopUpNet accepted or a matching status that reports the attempt is still pending | Accepted | false | Keep the hold. Pending status after Unknown leaves the payment in Unknown. |
| ElectroCo NOT_FOUND, AquaCo AQ-404, or TopUpNet not_found for a known attempt | Unknown | false | Keep the hold. A missing reference may still arrive or be processed. |
| Initial request timeout, or the separate TopUpNet confirmation deadline expires | Unknown | false | Keep the hold. Payments enters Unknown if still eligible and schedules status recovery. |
| Unexpected code, 5xx, transport failure, malformed or mismatched live/status payload, or generic SOAP fault | Unknown | false | Keep the hold and record a safe reason. An invalid callback is rejected at the HTTP boundary. |

For a live execution result, use DispatchStatus.DefinitiveOutcome, AcceptedPendingConfirmation, or Inconclusive as appropriate. HTTP codes alone carry no authority. A provider status lookup reads by the original reference and never starts execution. A permanently missing attempt may remain Unknown when the provider has no definitive evidence.

1. **Initial execution.** Apply the configured 10-second deadline to the single execution HTTP operation. Turn an inconclusive outcome into evidence. Proposed reason INITIAL_TIMEOUT uses the current OutcomeSource.LiveResponse category to identify the originating attempt.
2. **Accepted TopUpNet.** Persist one separate configurable final-confirmation deadline when acceptance is observed. The payment remains SentToBiller. Cancel or ignore that deadline after definitive evidence. If the payment still awaits a final result at the deadline, emit inconclusive evidence. Proposed reason CONFIRMATION_DEADLINE also uses LiveResponse to identify the original execution channel. Part 2 must confirm that interpretation of the existing enum before wiring either timeout path.
3. **Unknown.** Payments supplies the persisted UnknownSinceUtc to ScheduleStatusQueriesAsync in its transaction (T5). Schedule slots at +1, +5, and +15 minutes from that instant using stable keys for the payment, Unknown episode, and slot. Repeated delivery must not create extra slots or restart the timeline. Propose one outbound status request per slot, including transient failure, so the business budget stays at three. Agree with Part 2 how a crashed in-flight slot is accounted for. Cancel or ignore pending slots after definitive resolution. After the three inconclusive checks, keep the hold and await definitive evidence or support review.
4. **Delivery and races.** A final callback can arrive before the accepted reply or race a status query. Preserve definitive evidence and ignore a late pending result for lifecycle decisions. Save each distinct authorized observation with its outbox event. If Payments also uses a synchronous dispatch result, the event and return share the same EvidenceId and idempotent application path. Audit conflicting terminal observations. Preserve the original ActorContext on the claim and jobs; Payments recovers the original initiator from its persisted payment when applying evidence.

[Payment transaction flow](../architecture/docs/architecture/README.md) · [Payment outcome handler](../../src/Modules/Payments/Contracts/Interfaces/IPaymentOutcomeHandler.cs)

## Settlement exchange with Part 4

### Provider feed

Propose one common mock file format for the daily export. Integration resolves the logical SourceReference through the configured biller. The provider connection is authenticated by a dedicated mock credential. The checksum verifies the transferred bytes from that authenticated source. Compute SHA-256 over the exact downloaded UTF-8 body and compare with the declared lowercase hex digest. The time window uses Africa/Cairo calendar boundaries, start inclusive and end exclusive. The mock lists payments the provider received and confirmed.

```http
GET /v1/settlements/2026-12-09
Accept: application/json
Authorization: Bearer <configured mock credential>

200 OK
Content-Type: application/json
X-Content-SHA256: <SHA-256 of the exact response bytes>

{
  "schemaVersion": 1,
  "fileId": "EC-2026-12-09-FINAL-1",
  "cairoDay": "2026-12-09",
  "windowStartUtc": "2026-12-08T22:00:00Z",
  "windowEndUtc": "2026-12-09T22:00:00Z",
  "closed": true,
  "rowCount": 1,
  "rows": [
    {
      "rowId": "EC-ROW-001",
      "paymentRef": "PL-EX-0001",
      "amount": "350.00",
      "currency": "EGP",
      "status": "CONFIRMED",
      "providerReceivedAtUtc": "2026-12-09T10:01:00Z"
    }
  ]
}
```

### Import identity, completeness, and consumer contract

1. Part 4 requests import through ImportSettlementCommand with biller, CairoDay, configured SourceReference, and correlation ID. Integration fetches outside the transaction. It checks provider identity, checksum, file identity/day and window, row schema and supported currency/outcomes, and duplicate row IDs or payment references.
2. Key a file by (BillerId, CairoDay, fileId) and record the checksum. Identical bytes for the same key reuse the ImportId and existing event. Different bytes under the same key are a conflict. Corrections require a new file identity and an agreed Part 4 replacement policy.
3. **IsVerified** means the file came from the trusted provider and passed integrity and row validation. **IsComplete** requires verification plus the full declared Cairo-day window, closed flag, and a matching declared row count. A verified partial snapshot may be used for diagnostics with IsComplete false. Unverified files are quarantined. A closed daily file describes the provider's receipt period. An absent payment remains inconclusive whenever a later execution or a cross-day match is possible.
4. Store the immutable import and rows in Integration and enqueue SettlementReadyV1 with the committed snapshot. The example row becomes SettlementRow with PaymentReference PL-EX-0001, principal 350.00 EGP, Confirmed, ReceivedAtUtc 2026-12-09T10:01:00Z (provider receipt time), and SourceRowId EC-ROW-001. The import and event ReceivedAtUtc record PayLink's file reception time.
5. SettlementReadyV1 carries ImportId, BillerId, CairoDay, Checksum, IsComplete, and ReceivedAtUtc. Reconciliation reads GetSettlementQuery(ImportId, PageRequest), ordered by SourceRowId, to match the event's identity and checksum to the immutable snapshot and read IsVerified and rows. It compares against Payments' paginated SettlementPaymentsQuery at the same explicit CutoffUtc across all pages. Proposed cutoff source is NightlyRunDueV1, using a run key of (BillerId, CairoDay, ImportId, CutoffUtc) so repeats and either event order produce one comparison. Event receive time and file window end are separate from the Payments cutoff.
6. **HC7.** If the provider row above is Confirmed while PayLink recorded Failed/Refunded for that reference, Reconciliation reports an outcome mismatch for support. Automated comparison changes no financial state. A manual ResolveUnknown request needs an AuthoritativeEvidenceId. A settlement row ID and ImportId do not satisfy that contract. For manual settlement resolution, agree how Integration validates a matching execution and exposes a durable OutcomeEvidence with Source Settlement through its existing history/evidence read. Keep settlement absence out of automatic refusal.

[Settlement DTOs](../../src/Modules/Integration/Contracts/DTOs/SettlementDtos.cs) · [Settlement queries](../../src/Modules/Integration/Contracts/Queries/BillerQueries.cs) · [Payments cutoff query](../../src/Modules/Payments/Contracts/Queries/PaymentQueries.cs) · [ResolveUnknown request](../../src/Modules/Payments/Contracts/Commands/PaymentCommands.cs)

## Existing C# handoff

| Operation | Existing PayLink contract |
| --- | --- |
| Read configured capabilities and inquire | IBillerIntegrationApi.GetCapabilitiesAsync / InquireAsync take GetCapabilitiesQuery / BillerInquiryQuery. Inquiry returns BillerInquiryResult(Principal, BillReference, ExpiresAtUtc). Electricity and water samples omit expiry, so the result uses null. |
| Claim and send | IBillerExecutionApi.ClaimExecutionAsync takes ExecutionRequest and ITransactionContext. After commit, DispatchClaimedPaymentAsync takes DispatchClaimedPaymentCommand with the authorized claim and request and returns DispatchResult. |
| Normalize a live response, callback, or status | OutcomeEvidence holds EvidenceId, original PaymentReference, ServiceKey, outcome, authority, source, receipt time, optional principal/external reference/reason, and correlation. Integration publishes BillerOutcomeObservedV1(Evidence); Payments can apply it through IPaymentOutcomeHandler. |
| Read status or history and schedule Unknown checks | IBillerIntegrationApi.QueryStatusAsync asks the provider for status. GetEvidenceAsync and GetBillerHistoryAsync read saved normalized observations. IBillerExecutionApi.ScheduleStatusQueriesAsync participates in the caller's transaction. |
| Hand off settlement | ImportSettlementCommand → SettlementImportResult and SettlementRow → SettlementReadyV1 → GetSettlementQuery / SettlementPage. Reconciliation owns the comparison and report. |

The proposed public surface uses the current C# types. The callback deduplication record is private. The two semantics to review with consumers are the existing enum's meaning for local timeouts and how validated settlement rows become evidence suitable for support resolution.

## Working decisions for the Part 3 implementation

The coordinator authorized these assumptions so the implementation can proceed. The teams can review the assumptions against their own code before integration.

- **TopUpNet quote and deadline.** Use the existing inquiry contract with `mobile` as a string and the requested principal `amount` as a decimal input. Return the provider quote reference as `BillReference`. Use ten minutes as the configurable mock quote lifetime and, separately, ten minutes after first acceptance as the default final-confirmation deadline. Keep the initial execution timeout at ten seconds and preserve the original payment reference throughout.
- **Evidence and retries.** Use `OutcomeSource.LiveResponse` for the execution channel, with `INITIAL_TIMEOUT` or `CONFIRMATION_DEADLINE` distinguishing locally observed deadlines. The direct return and outbox copy of one observation share `EvidenceId`. Payments applies both through its idempotent outcome path and recovers the original actor from its stored payment. Each of the three persisted status slots authorizes one outbound query. A crash after consuming a slot leaves the later slots available. An authoritative terminal result requires a matching success or a recorded refusal that fences the reference against later execution.
- **Settlement comparison.** Use provider receipt time for the export's Cairo business day. Reconciliation uses the nightly run's `CutoffUtc` on every Payments page and matches by original payment reference, including an adjacent-day check when the receipt and dispatch straddle midnight. A partial export or unverified comparison yields diagnostics. A correction requires a new provider file ID and a new comparison that references the prior report. Preserve both import records. Ordinary absence remains inconclusive for financial resolution.
- **Manual resolution.** Use the existing `AuthoritativeEvidenceId` only when Integration has stored independently matched, verified terminal evidence. For a confirmed settlement row, Integration can derive `OutcomeEvidence` with source `Settlement` after validating the stored execution and expose it through its existing reads. Reconciliation reports discrepancies. Authorized support goes through Payments for state changes.
- **Catalog.** Use the existing `Administrator` actor role for Product Admin. Retain versioned enable/disable, with service activation requiring a configured provider capability. Commit administrative Audit with the Catalog write. Keep service range checks distinct from Payments/Fraud admission.

## Teammate sign-off questions

| Reviewer | Question | Implementation affected |
| --- | --- | --- |
| Part 2 with Part 3 | Confirm original reference and post-commit send handoff, exact principal/provider-reference checks and terminal refusal guarantees. Does a TopUpNet quote using typed mobile and amount inputs fit confirmation? | The production claim-to-send path and TopUpNet quote integration. |
| Part 2 with Part 3 | Approve the confirmation deadline, timeout source/reason convention, deduplicated status-slot policy, and one idempotent path for direct and event evidence. Confirm which component restores the original actor. | Timeout/deadline transitions, final callback application, and full HC2/HC6. |
| Part 4 with Part 2 and Part 3 | Confirm provider-receipt Cairo day versus PayLink inclusion, the Payments cutoff, trigger ordering, and partial/corrected file policy. What happens when dispatch before Cairo midnight arrives after midnight? | Rules for reporting missing items, corrected imports, and the integrated HC7 comparison. |
| Parts 2 and 4 with Part 3 | Confirm whether support needs settlement-derived AuthoritativeEvidenceId and which complete, matched observations qualify. | Settlement-driven manual resolution. |

### Teammate review checklist

- Trace PL-EX-0003 from send through status and callback. Check the original reference and principal at every boundary.
- Verify Pending, temporary 404, malformed response, and timeout preserve the hold. Verify the explicit refusal cannot execute later.
- Review the 12-second ElectroCo and duplicate TopUpNet fixtures. Each should yield one execution attempt and one set of financial effects where the other modules are wired.
- Check the raw-body signature and duplicate ACK contract, including same ID with changed body and a database failure before acknowledgment.
- Review one complete file, a replay, a partial snapshot, a changed-content conflict, and a cross-midnight payment. Confirm HC7 produces a report.
- Confirm or correct the recorded working decisions before cross-module verification.
