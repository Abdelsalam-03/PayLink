# Member 2 — User Stories FR-8 through FR-14

> **DRAFT ONLY.** Complete the stories and acceptance criteria; open a PR. Member 2 will review and merge these into `docs/requirements.md`. The descriptions below are prompts, not finished user stories.

## FR-8 — Bill inquiry including amount, fee and total

- **Priority:** Must
- **User story:** As a customer, I want to enter my meter, account or phone number and see the bill amount, fee and total, so that I know exactly what I will be charged before I confirm.
- **Acceptance criteria:**
- *Scenario 1: Successful inquiry*
  - **Given** an active customer and an active biller that reports a bill of 350.00 EGP,
  - **When** the customer requests an inquiry with a valid identifier,
  - **Then** the response shows the bill amount 350.00, the fee 2.50 and the total 352.50 EGP.
- *Scenario 2: Promotion fee*
  - **Given** the biller has an active promotion period,
  - **When** the customer inquires during that period,
  - **Then** the response shows a fee of 0 EGP and the total equals the bill amount.
- *Scenario 3: No side effects*
  - **Given** a successful inquiry,
  - **When** the response is returned,
  - **Then** no funds are held, no ledger entry is written and no payment is created.
- **Additional failure/boundary scenarios:**
  - **Unknown identifier:** **Given** the biller reports that the identifier does not exist, **When** the customer requests an inquiry, **Then** a clear "bill not found" error is returned and no fee is shown.
  - **Biller unavailable:** **Given** the biller is inactive or does not answer, **When** the customer requests an inquiry, **Then** a clear biller-unavailable error is returned.
- **Open questions / assumptions:**
  - **Assumption: the fee shown at inquiry is recalculated when the payment is confirmed (see FR-9).**
  - **Ambiguity: how long an inquiry result stays valid before it must be repeated. The brief does not say.**
  - **Ambiguity: NetCo has no live inquiry (brief 2.4), so this story does not apply to it. Needs a team decision on how NetCo bills are shown, or whether NetCo is out of scope (it is optional).**

## FR-9 — Pay a bill from wallet

- **Priority:** Must
- **User story:** As a customer, I want to confirm payment of an inquired bill from my wallet, so that the biller is paid without me using another channel.
- **Acceptance criteria:**
- *Scenario 1: Successful payment*
  - **Given** an active customer with an available balance of at least the total, and checks that pass,
  - **When** the customer confirms the payment with an idempotency key,
  - **Then** a payment with a unique reference is created, the total (bill amount plus fee) is held, the payment is sent to the biller and, on confirmation, becomes Completed and the held funds are charged.
- *Scenario 2: Exact balance boundary*
  - **Given** the available balance equals the total exactly,
  - **When** the customer confirms the payment,
  - **Then** the payment is accepted and the available balance becomes 0.00.
- *Scenario 3: Insufficient funds*
  - **Given** the available balance is lower than the total,
  - **When** the customer confirms the payment,
  - **Then** the payment is Rejected with an insufficient-funds reason, and no hold or biller call occurs.
- *Scenario 4: Check failure*
  - **Given** the account is blocked, or a limit or velocity check fails (FR-18, FR-19),
  - **When** the customer confirms the payment,
  - **Then** the payment is Rejected with the specific reason, before any hold or biller call.
- **Additional failure/boundary scenarios:**
  - **Fee changed since inquiry:** **Given** the fee changed between inquiry and confirmation, **When** the customer confirms the payment, **Then** the payment is not processed and the customer is shown the updated total to confirm again.
- **Open questions / assumptions:**
  - **Ambiguity: what happens if the fee changes between inquiry and confirmation. Assumed: the payment is not processed and the customer confirms the new total.**
  - **Ambiguity: whether the 5 to 10,000 EGP single-payment limit applies to the bill amount or to the total including the fee. The brief does not say.**

## FR-10 — Idempotent duplicate request handling

- **Priority:** Must
- **User story:** As a customer, I want a repeated or retried payment request to be recognized, so that a double tap or network retry never charges me twice.
- **Acceptance criteria:**
- *Scenario 1: Duplicate after completion*
  - **Given** a payment was created with idempotency key K,
  - **When** a request with key K and the same details is received again,
  - **Then** the original payment result and reference are returned, with no new payment, hold, ledger entry or biller call.
- *Scenario 2: Duplicate while processing*
  - **Given** the payment for key K is still in progress (for example SentToBiller or Unknown),
  - **When** the same key is submitted again,
  - **Then** the current status of the original payment is returned and no second payment starts.
- *Scenario 3: Concurrent duplicates*
  - **Given** two requests with the same key arrive at the same moment,
  - **When** both are processed,
  - **Then** exactly one payment exists and one hold is made.
- *Scenario 4: New key*
  - **Given** a payment with key K exists,
  - **When** the customer submits a new request with a different key for the same bill,
  - **Then** it is treated as a new payment and goes through all normal checks.
- **Additional failure/boundary scenarios:**
  - **Missing or conflicting key:** A request with no idempotency key is rejected with a validation error, and a reused key with different details (amount, biller or identifier) is rejected as a conflict.
- **Open questions / assumptions:**
  - **Assumption: the idempotency key is unique per payment (`payment.idempotency_key` is a unique key in the ER diagram).**
  - **Ambiguity: reuse of a key with different details. Assumed: rejected as a conflict. The brief only says a repeated request returns the original result.**
  - **Ambiguity: how long idempotency keys are remembered. The brief does not say.**
  - **Ambiguity: whether a key from a Rejected payment can be reused to try again, or the Rejected result is returned.**

## FR-11 — Enforce payment state transitions

- **Priority:** Must
- **User story:** As a support employee, I want payments to follow only valid state transitions, so that payment history is trustworthy and money is never handled inconsistently.
- **Acceptance criteria:**
- *Scenario 1: Valid transitions*
  - **Given** a payment in a given state,
  - **When** an allowed transition occurs: Initiated to FundsHeld or Rejected; FundsHeld to SentToBiller; SentToBiller to Completed, Failed or Unknown; Unknown to Completed or Failed; Failed to Refunded,
  - **Then** the new state is saved and a payment event with the time, reason and actor is recorded.
- *Scenario 2: Invalid transition*
  - **Given** a payment is Completed,
  - **When** a process tries to move it to Failed, or any state not allowed from the current one,
  - **Then** the change is refused, the state is unchanged and the attempt is audited.
- *Scenario 3: Final states*
  - **Given** a payment is Completed, Rejected or Refunded,
  - **When** any later event such as a late callback or retry result arrives,
  - **Then** the state does not change and the event is only logged.
- **Additional failure/boundary scenarios:**
  - **Concurrent updates:** **Given** a callback and a retry result for the same payment arrive together, **When** both try to update the state, **Then** exactly one transition is applied and the other is refused.
- **Open questions / assumptions:**
  - **None for the transition table itself: brief 2.5 fully specifies the allowed transitions and the final states.**
  - **Assumption: an attempted invalid transition is refused and audited. The brief does not say what must happen to the attempt.**

## FR-12 — Hold funds before biller request and release on failure

- **Priority:** Must
- **User story:** As a customer, I want my money reserved before the biller is contacted and returned if the payment fails, so that I am neither double-spending nor losing money.
- **Acceptance criteria:**
- *Scenario 1: Hold before biller call*
  - **Given** a payment passes all checks,
  - **When** the system prepares to contact the biller,
  - **Then** a ledger entry moves the total from available to held, the payment becomes FundsHeld, and only then is the biller called.
- *Scenario 2: Charge on completion*
  - **Given** a payment in SentToBiller,
  - **When** the biller confirms,
  - **Then** the held funds are charged as bill amount plus fee income, and the held balance for this payment is 0.
- *Scenario 3: Release on failure*
  - **Given** the biller refuses, or an Unknown payment is confirmed as not received,
  - **When** the payment becomes Failed,
  - **Then** a new ledger entry moves the total from held back to available, the payment becomes Refunded and the release is audited.
- *Scenario 4: Unknown keeps the hold*
  - **Given** a payment is Unknown,
  - **When** time passes without confirmation,
  - **Then** the funds stay held and are never released automatically.
- **Additional failure/boundary scenarios:**
  - **Hold fails:** **Given** the hold cannot be recorded, **When** the payment is processed, **Then** the biller is not called and the payment is Rejected.
  - **Ledger boundary:** Balances are only changed by adding ledger entries (never by overwriting a balance), and the available balance never goes below 0.
- **Open questions / assumptions:**
  - **Ambiguity: the requirement bundles two behaviors (hold, and release on failure). Kept as one story to preserve the FR-12 numbering; the hold and the release are separate scenarios.**
  - **Assumption: if the hold cannot be recorded, the biller is not called and the payment is Rejected. The brief does not say.**

## FR-13 — Unknown status and retry behavior

- **Priority:** Must
- **User story:** As a customer, I want a payment that gets no biller answer to be checked again before anything is decided, so that I am not refunded while the biller may have been paid.
- **Acceptance criteria:**
- *Scenario 1: Timeout*
  - **Given** a payment is SentToBiller,
  - **When** the biller gives no answer within 10 seconds,
  - **Then** the payment becomes Unknown, the funds stay held and the customer sees "payment is being processed".
- *Scenario 2: Retry confirms payment*
  - **Given** a payment is Unknown,
  - **When** a re-query after 1, 5 or 15 minutes shows the biller received it,
  - **Then** the payment becomes Completed and the held funds are charged.
- *Scenario 3: Retry confirms no payment*
  - **Given** a payment is Unknown,
  - **When** a re-query shows the biller did not receive it,
  - **Then** the payment becomes Failed and the funds are released (FR-12).
- *Scenario 4: Still unknown*
  - **Given** the re-queries after 1, 5 and 15 minutes give no answer,
  - **When** the last retry ends,
  - **Then** the payment stays Unknown with funds held until nightly reconciliation (FR-26) resolves it, and support can see it (FR-20).
- **Additional failure/boundary scenarios:**
  - **Original reference and no automatic refund:** A re-query uses the original payment reference and never sends a new payment, and a payment is never refunded automatically while Unknown.
- **Open questions / assumptions:**
  - **Ambiguity: whether a late biller answer that arrives between retries is accepted. Assumed: yes, as a valid Unknown to Completed or Failed transition.**
  - **Ambiguity: what happens to a payment that is still Unknown after the nightly reconciliation. The brief says only that it is never refunded automatically.**
  - **Ambiguity: the 10 second timeout is stated for live billers only. NetCo (daily batch) is not covered.**

## FR-14 — TopUpNet asynchronous callbacks and duplicate handling

- **Priority:** Must
- **User story:** As a customer buying a mobile top-up, I want PayLink to process TopUpNet's later result exactly once, so that my payment ends as Completed or is returned without double effects.
- **Acceptance criteria:**
- *Scenario 1: Callback success*
  - **Given** TopUpNet accepted the request and the payment is waiting for the result,
  - **When** TopUpNet calls back with `success`,
  - **Then** the payment becomes Completed, the held funds are charged and the customer is notified.
- *Scenario 2: Callback failed*
  - **Given** the same waiting payment,
  - **When** TopUpNet calls back with `failed`,
  - **Then** the payment becomes Failed, the funds are released and the customer is notified of the failure.
- *Scenario 3: Duplicate callback*
  - **Given** a callback for this reference was already processed,
  - **When** the same callback arrives again,
  - **Then** TopUpNet receives a normal acknowledgement and there is no second ledger entry, state change or notification.
- *Scenario 4: Callback resolves Unknown*
  - **Given** a TopUpNet payment is Unknown after a timeout,
  - **When** the callback arrives,
  - **Then** the payment moves to Completed or Failed according to the result.
- **Additional failure/boundary scenarios:**
  - **Unknown reference:** A callback for a reference that does not exist is rejected and audited, and changes nothing.
  - **Conflicting callback:** A callback that contradicts the final state (for example `failed` after Completed) is ignored and audited, and the state does not change.
- **Open questions / assumptions:**
  - **Ambiguity (important): brief 2.5 has no state for TopUpNet's "accepted" reply, and it lists a callback only as a way out of Unknown. Decision needed: does an accepted TopUpNet payment stay SentToBiller, or move to Unknown while it waits for the callback?**
  - **Ambiguity: how long to wait for a callback before the retry rules of FR-13 start.**
  - **Open question: whether callbacks are authenticated (for example by a shared secret or signature). Recommended: yes; to be agreed.**
  - **Assumption: a callback that contradicts a final state (for example `failed` after Completed) is ignored and audited.**