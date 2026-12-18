# Payments ↔ Integration T2 handoff (Part 3 implementation)

`IBillerExecutionApi` is the existing public boundary. Payments owns the payment row,
dispatch intent, and state transition. Integration owns `integration.execution_claims`,
the unique claim on the original payment reference, and the one-attempt send. No public
contract was changed for this slice.

## Part 2 call sequence

1. In the Payments T2 coordinator, lock and verify the durable payment intent and its
   current payment state. Call `ClaimExecutionAsync(request, transaction, ct)` with the
   same `ITransactionContext` used by the Payments state update. Use the original
   `PaymentReference`, validated inputs, bill reference, exact principal, `IntentId`,
   and original `ActorContext` from the durable intent. A failed claim rolls back T2.
2. If the claim is `NewlyAcquired`, move the Payments state/intent to the transport
   handoff state within T2. Commit T2 once. Keep the returned `Authorization` only in
   the current worker. A `PreviouslyClaimed` result has no authorization. Payments
   must take the status recovery path and must never enqueue another execution.
3. After T2 has committed, only the fresh claimant calls
   `DispatchClaimedPaymentAsync(new DispatchClaimedPaymentCommand(authorization,
   request), ct)`. Integration commits `claimed → started` before calling ElectroCo.
   This database transition fences replay even if the first worker crashes. Its
   live observation and `BillerOutcomeObservedV1` outbox event then commit together.
4. A `DefinitiveOutcome` is evidence for Payments T3/T4 verification. An
   `Inconclusive` result, a crash, or a previously claimed execution follows
   read-only status recovery. `AcceptedPendingConfirmation` follows the separate
   final-confirmation deadline. Payments must still verify evidence and own the
   money/state transaction.

The claim method has `ITransactionContext` because the claim and Payments handoff
must commit or roll back together. Dispatch has no caller transaction because it
performs provider I/O after commit. Internally, Integration uses short transactions
to mark the attempt started and later save evidence plus its outbox event. It holds
no database transaction across HTTP.

## Crash and concurrency semantics

| Window | Durable state | Next worker action |
| --- | --- | --- |
| T2 rollback | No claim | A later T2 may acquire a fresh claim. |
| T2 commit, before dispatch | Claimed | Recovered worker has no authorization and queries status. |
| Start commit, before/inside HTTP | Started | Query status; never transmit execution again. |
| Provider response, before evidence commit | Started | Query status; never transmit execution again. |
| Evidence commit | Started plus observation and outbox | Consume the event idempotently; query status if needed. |

The original reference and request fingerprint bind the claim to one service,
principal, bill reference, inputs, actor, and intent. A conflicting request returns
`IdempotencyConflict`. The actor record includes `OriginalInitiator`; the correlation
ID is also stored on the claim and emitted in the outbox metadata. Status queries
read the stored principal before judging a provider response authoritative.

## Part 2 review points

- Payments should persist its exact `ExecutionRequest` or reconstruct it without
  changing any fingerprinted field. It must use one request object for claim and
  dispatch in the fresh worker.
- Payments must not call dispatch on a previously claimed result, regardless of
  current payment state. A worker restart goes directly to status recovery.
- Payments should consume `BillerOutcomeObservedV1` by evidence ID in its inbox,
  then verify payment reference, service, amount, and state before T3/T4/T5.
- `ScheduleStatusQueriesAsync` is reserved for the next status-scheduler slice. It
  currently returns `TransientInfrastructureError`, so Payments must not assume
  automatic status recovery is active yet.

The Payments module in this checkout still has only `AddPaymentsModule`; there is no
T2 coordinator or call site to modify. The owner can use this sequence when that
implementation arrives. The integration tests exercise the database boundary with
controlled provider responses until the shared T2 hard-case test can be written.
