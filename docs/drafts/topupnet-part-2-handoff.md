# TopUpNet callback and confirmation handoff to Payments

This records the local Part 3 implementation decision from the [provider wire contract](biller-platform-wire-contracts.md). Payments owns payment state and the confirmation policy. Integration owns the unique dispatch claim, the durable deadline trigger, and the callback receipt/evidence/outbox transaction.

## What Integration now produces

- `POST /v1/topups` uses the original `PaymentReference` as `clientRef`. A matching 202 `accepted` response produces `OutcomeEvidence` with `Outcome=Accepted`, `IsAuthoritative=false`, `Source=LiveResponse`, and `DispatchStatus.AcceptedPendingConfirmation`. The execution claim is already marked `started`; it cannot be sent again.
- `POST /api/v1/callbacks/topupnet` authenticates the exact raw body, checks the stored claim's biller, service, original reference, principal, and any bound provider reference, then atomically commits one callback receipt, `OutcomeEvidence`, and `BillerOutcomeObservedV1` outbox item. The event metadata uses the correlation ID from the original execution claim. The claim retains the original `ActorContext` JSON for cross-module reconstruction.
- A recorded `success` callback is authoritative `Confirmed`. A recorded `failed` callback with `FINAL_NO_TOPUP` is authoritative `Refused`. Identical deliveries return 204 without another event. A conflicting reuse of event ID returns 409. A callback can reach Integration before the 202 response is saved; its final outcome must take precedence over any later accepted observation.
- Status lookup uses `GET /v1/topups/{originalPaymentReference}`. A matching `accepted` response is still pending, and `not_found` is inconclusive. It never submits another execution.

## Payments owner action

1. On accepted evidence, leave the payment in `SentToBiller` with its hold. Integration persists a separate `ConfirmationDeadlineDueV1` job with the accepted observation. Its default is 10 minutes, configurable through `ConfirmationDeadlineMilliseconds`. Do not reset it on repeated acceptance.
2. At that deadline, Integration emits an inconclusive `OutcomeSource.LiveResponse` observation with reason `CONFIRMATION_DEADLINE` if it has not recorded a definitive outcome. Payments must then enter `Unknown`, retain the hold, and call `ScheduleStatusQueriesAsync` in its T5 transaction. Status recovery uses the original reference and never sends another execution.
3. Consume `BillerOutcomeObservedV1` idempotently by `EvidenceId` and payment reference. Check principal and service against the payment's stored terms. Apply one terminal outcome once, including when callback races with 202 or status. Retain the payment's original initiator when posting money and notifying the customer.

`src/Modules/Payments/ModuleRegistration.cs` is currently a stub, so the deadline job and event exist but the Payments state transition and fund hold behavior cannot run end to end yet. The owner should review the 10-minute default, the `CONFIRMATION_DEADLINE` evidence mapping, and the pending-versus-final race before implementing that lifecycle step.

## Local mock configuration

PayLink Integration uses `PayLink:Integration:Billers:topupnet:{BillerId,ServiceId,BaseUrl,CallbackSecret,TimeoutMilliseconds,ConfirmationDeadlineMilliseconds}`. The mock uses `TopUpNet:{CallbackUrl,CallbackSecret,CallbackDelayMilliseconds,WorkerIntervalMilliseconds,QuoteTtlSeconds,Outcome,DataDirectory}`. `Outcome=failed` records a fenced `FINAL_NO_TOPUP`; otherwise the final result is success. Mount `DataDirectory` as a writable volume for attempts and callback retry state. Configure the same dedicated callback secret on both sides, supply it through local environment or secret configuration, and use HTTPS outside the local mock network. No secret belongs in committed appsettings.
