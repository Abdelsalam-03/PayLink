# Part 3 recovery handoff and HC2 evidence

Integration uses the existing 10-second default `HttpClient.Timeout` on the single ElectroCo execution request. It persists an inconclusive `INITIAL_TIMEOUT` observation and never resends execution. The 12-second ElectroCo component test uses a handler that waits 12 seconds and observes one execution send and `BillerOutcome.Unknown` after the 10-second deadline.

| Time from event | Integration durable action | Payments owner action |
| --- | --- | --- |
| ElectroCo send +10 seconds | `INITIAL_TIMEOUT` evidence and `BillerOutcomeObservedV1`; dispatch remains fenced at one send | Keep full hold, enter `Unknown`, return a processing response, persist `UnknownSinceUtc` |
| TopUpNet accepted | Accepted evidence/outbox and one `ConfirmationDeadlineDueV1` job due in 10 minutes by default | Remain `SentToBiller` with full hold |
| TopUpNet accepted +10 minutes, no final | One `CONFIRMATION_DEADLINE` Unknown evidence/outbox | Enter `Unknown` with full hold and persist `UnknownSinceUtc` |
| Unknown +1, +5, +15 minutes | Three stable `StatusCheckDueV1` jobs using the original payment reference; at most one provider status send per slot | Call `ScheduleStatusQueriesAsync` once in the T5 transaction and apply resulting evidence idempotently |
| Any authoritative result | Integration deactivates its recovery episode; later jobs skip provider I/O | Apply terminal outcome once; cancel or ignore pending confirmation/Unknown work |

The status scheduler requires a committed execution claim and an inconclusive Integration observation. It inserts the episode and all three jobs in the caller's transaction, using the claim's original `ActorContext`. The job handler commits a unique slot admission before provider I/O; a crash after that admission can consume the slot without an observation, but cannot cause a second status request. The remaining slots still run. A late status response is discarded if definitive evidence won the race. Each saved observation and its `BillerOutcomeObservedV1` outbox item share one transaction and `EvidenceId`. Status and evidence/history queries remain available through `IBillerIntegrationApi`; history pages newest first with a stable cursor.

The current `Payments` module is a contract-only stub. Therefore **HC2 is component evidence only**: `ElectroCoTimeoutTests.Twelve_second_provider_response_exceeds_ten_second_initial_deadline` proves timeout normalization and one send. It cannot prove a real wallet hold or a processing HTTP response until Payments and Accounts & Wallet implement their state/posting path. The PostgreSQL timeline tests define expected counts (one execution, three status sends, three status attempts, four evidence rows, four outbox rows) but require `PAYLINK_TEST_POSTGRES` and PostgreSQL 17 to run.

Payments must also provide a terminal-resolution signal for support resolutions that happen outside Integration's own evidence path. Integration currently stops jobs when it records a definitive provider result; it cannot observe a support-only Payments resolution while Payments has no implementation. The Payments owner should choose whether to call a cancellation seam in T3/T4 or publish a terminal event that Integration consumes before full-stack recovery is enabled.
