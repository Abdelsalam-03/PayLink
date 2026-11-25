# PayLink — Requirements Pack

# PayLink — Problem Summary

## Problem Summary

PayLink is a bill-payment and wallet backend. Customers pay utility and service bills (electricity, water, mobile top-up and internet) from a prepaid digital wallet, either through the mobile app or through an agent. Each biller exposes its own way of checking a bill and accepting a payment. Some answer immediately, some are slow, and some, like TopUpNet, confirm the result later through a callback.

The problem we address is not paying a bill in the ideal case. It is paying correctly when something goes wrong. A slow network can make the app send the same request twice. A biller may take too long to answer, so we do not know if the payment was received. A confirmation may arrive late, or twice. We have not collected evidence of failures in any existing service, so we treat these as risks the system must be designed to prevent, not as confirmed problems.

These risks matter because PayLink holds customers' money. A double charge, a charge for a payment the biller never received, or a wallet balance that does not match the real money movements would cost customers money and PayLink their trust, and could attract regulatory attention. PayLink therefore keeps a record of every money movement, reserves funds before contacting a biller, and moves each payment through a fixed set of statuses. The customer sees the full amount before paying and the true status afterwards. A payment whose outcome is uncertain is checked again before any money is returned. PayLink is a bill-payment and wallet backend, not a full banking platform.

## Key Problems Addressed

- Customers need to know the bill amount, fee and total before they commit to paying.
- Repeated requests, caused by slow or unstable networks, can lead to the same bill being charged twice.
- A biller that does not answer in time leaves the payment outcome uncertain.
- Late or duplicated biller callbacks can cause a payment to be applied more than once.
- Funds that are reserved for a failed payment must be returned, and must not be returned while the biller may still have received the payment.
- Wallet balances must always match the recorded money movements.
- Customers and support staff need a clear, trustworthy payment status and history.

## Project Objective

The objective of PayLink is to give customers one reliable place to pay their bills from a wallet, while making sure every payment ends in a clear, correct and traceable outcome. The system should never charge twice, never lose money when a biller is slow or silent, and never leave a customer unsure of the result. It should also make it easy to add new billers, and stay dependable on the busiest days of the month.

## Stakeholders

# PayLink — Stakeholder Analysis

Facts come from the project brief (sections 2.1 to 2.7).
**[I]** marks an inferred stakeholder or responsibility. **[A]** marks an assumption that needs confirming.
"Direct" means the stakeholder interacts with the system. "Indirect" means the stakeholder influences it or is affected by it.

## Stakeholder analysis

| Stakeholder | Type | Responsibilities | Main concerns |
|---|---|---|---|
| Customer (direct) | External | Inquires about bills, confirms payments from the wallet, tops up, retries on a slow network | Seeing amount, fee and total first; no double charge; no money lost or stuck while a payment is Unknown; clear status messages |
| Agent (direct) | External | Pays bills or tops up on a customer's behalf and earns 40% of the fee | Correct, timely commission; payments not wrongly blocked by limits |
| Support employee (direct) | Internal | Searches payments by reference, blocks and unblocks accounts, reviews reconciliation differences | Complete payment history; Unknown payments visible; authority to act is clear **[A]** |
| Product administrator (direct) | Internal | Manages billers and services, edits fees and limits, views daily totals | Changing rules without redeploying; every change audited; a wrong fee or limit affecting live payments |
| TopUpNet (direct, system integration) | External | Replies "accepted", then calls back with `success` or `failed`; may send duplicates | Each payment received once; callbacks acknowledged reliably; unique references |
| Other billers: ElectroCo, AquaCo, NetCo (direct, system integration) | External | Confirm or refuse payments; send settlement files; NetCo also sends result files | Correct and unique payments; settlement matching PayLink's records |
| SMS / push provider (direct, system integration) | External | Deliver payment notifications | Bounded retries (3), so an outage does not block payments |
| Development and DevOps team (direct) | Internal | Builds, tests, deploys and maintains the system | Unambiguous, testable requirements; business rules kept in configuration; adding a biller without changing other modules |
| PayLink management (indirect) | Internal | Sponsors the backend; wants it correct with money, extensible and ready for peak days | Customer trust, financial loss, outages on the busiest day |
| Regulators (indirect) **[I]** | External | Oversee a company that holds customer money; the brief says only that PayLink "may face regulators" | Auditability and accountability of every money movement **[A]** |
| Fraud / security function (indirect) **[I]** | Internal | Owns limits, velocity rule and blocking policy; the brief defines the rules but no team | Abuse and bursts blocked without blocking legitimate customers |
| Instructors and TAs (indirect) | External | Set the fixed rules and grade requirements | Complete, testable, consistent, prioritised requirements |

## 1. Most critical stakeholders

- **Customer:** holds the money at risk. Their needs drive FR-8 to FR-13: fee visibility, idempotency, hold and release.
- **TopUpNet and other billers:** their protocols fix the integration rules, including the timeout, the Unknown state and duplicate callbacks (FR-13, FR-14).
- **Support employee and administrator:** they are the only people who can fix problems. They need audit, search and visibility (FR-20, FR-25, FR-26).
- **PayLink management and regulators:** they set the accountability bar, "zero double charges" and "100% audited".

## 2. Conflicting interests

- **Customer vs. integrity:** a customer wants a fast refund, but an Unknown payment stays held until the biller's answer is certain (brief 2.5).
- **Administrator vs. audit:** editable fees and limits (FR-24) must still be fully logged (FR-25).
- **Agent vs. fraud rules:** agents want smooth payments, but the daily limit and velocity rule can block them.
- **Support vs. privacy:** support needs payment detail, but access to customer data should be limited **[A]**.
- **Biller vs. customer:** TopUpNet's late callback can arrive after the customer sees "being processed".

## 3. Missing information and assumptions

| Item | Status |
|---|---|
| Regulator identity, authority and requirements | **[A]** Not named in the brief |
| Fraud / security team | **[I]** Rules exist, owner does not; treat as support/admin until confirmed |
| Finance or accounting staff | **[A]** Reconciliation reports go to "support", so finance is unconfirmed |
| Push and email providers | **[A]** Only an SMS provider is mentioned |
| Support's exact permissions (view, block, approve refunds) | **[A]** Only FR-20, FR-21 and FR-27 hint at them |
| Customer data-protection obligations | **[A]** Not mentioned |
| Mobile network operator behind TopUpNet | **Not included**; no evidence in the brief |


## User stories and acceptance criteria
## FR-1 — Customer registration with basic verification

- **Priority:** Must
- **User story:** As a Customer, I want to register for PayLink using my personal information and verify my mobile number, so that I can securely access my account and pay my bills.
- **Acceptance criteria:**
- *Scenario 1: Successfull registration*
  - **Given** a non-registered customer,
  - **When** they enter a valid name, unique mobile number and a password contains at least 8 characters, and submits the form, 
  - **Then** the system creates their account with a pending verification status and sends an SMS verification code to their mobile number. 
- *Scenario 2: Successfull verification*
  - **Given** a customer has registered and received a verification code,
  - **When** they enter the correct inexpired code,
  - **Then** the system marks their mobile nummber as verified and activates their account at the basic verification level.
- *Scenario 3: Dublicate mobile number*
  - **Given** a mobile number is already registered
  - **When** a visitor attempts to register using that number
  - **Then** the account creation fails and an appropriate message is viewed to the customer.
- *Scenario 4: Invalid or missing field*
  - **Given** a missing or invalid field
  - **When** a visitor forgot to fill all the fields or sent an invalid field
  - **Then** the system prevents the registration and displays a validation errors for the relevant field.
- **Additional failure/boundary scenarios:**
  - **An incorrect or expired verification code is entered.**
  - **The customer does not received a verification code and requests another code.**
- **Open questions / assumptions:** 
  - **How long should the verification code remain valid?**
  - **How many verification attempts are allowed?**
  - **Can customers log in before completing mobile verification?.**

## FR-2 — Upgrade customer to verified level

- **Priority:** Should
- **User story:** As a Customer, I want verify my account, so that I can hit higher transaction limits via PayLink.
- **Acceptance criteria:**
- *Scenario 1: Submit identity verification*
  - **Given** a logged-in customer whose account has basic verification,
  - **When** they request identity verification and submits his identity document,
  - **Then** their account's identity verification status is pending until one employee reviews it.
- *Scenario 2: Successfull identity verification*
  - **Given** the customer whose account's verification status is pending,
  - **When** an employee checks and approves the submitted document,
  - **Then** the accounts identity status is changed to verified.
- *Scenario 3: Failed identity verification*
  - **Given** the customer whose account's verification status is pending,
  - **When** an employee checks and rejects the submitted document,
  - **Then** the verification fails and a relevant message is viewed to the customer.
- **Open questions / assumptions:** 
  - **Assumption: the second level account verification is identity verification**

## FR-3 — Wallet balance and transaction history

- **Priority:** Must
- **User story:** As a customer, I want to view my ballance and transaction history, so that I can track my expenditures.
- **Acceptance criteria:**
- *Scenario 1: Successfull scenario for ballance view*
  - **Given** a logged-in customer, who wants to view their wallet balance,
  - **When** they request their wallet balance,
  - **Then** the system displays their current available balance and held balance.
- *Scenario 2: Successfull scenario for history view*
  - **Given** a logged-in customer, who wants to view their transaction history,
  - **When** they request their transaction history,
  - **Then** the system displays their transactions with the date, amount, type and status of each transaction.

## FR-4 — Wallet top-up

- **Priority:** Must
- **User story:** As a customer, I want top up my wallet through and authorized agent, so that I can pay my bills.
- **Acceptance criteria:**
- *Scenario 1: Successfull scenario*
  - **Given** an authorized agent and a customer with an active account,
  - **When** the agent receives a cash and the customer's account identifier, and sends a valid top-up transaction,
  - **Then** the system credits the customer's wallet with the specified amount.

## FR-5 — Ledger-based balances

- **Priority:** Must
- **User story:** As a system, I want to create a ledger entry for each balance change, so that I can ensure transaction traceability and financial consistency.
- **Acceptance criteria:**
- *Scenario 1: Successfull scenario*
  - **Given** a customer tried to change their balance,
  - **When** they pay a bill or top up their wallet,
  - **Then** a ledger entry is created with the balance and the direction.

## FR-6 — Admin manages billers and services

- **Priority:** Must
- **User story:** As an admin, I want manage billers and services, so that the customers can access an accurate bill payment catalog.
- **Acceptance criteria:**
- *Scenario 1: Add a biller*
  - **Given** a logged in admin,
  - **When** they submit a valid information for a new biller,
  - **Then** the system creates the biller and makes it available in the catalog.
- *Scenario 2: Update a biller or service*
  - **Given** a logged in admin and an existing biller or service,
  - **When** the admin submits a valid change,
  - **Then** the system saves the changes and reflects them in the catalog.
- *Scenario 3: Diactivate a biller or service*
  - **Given** a logged in admin and an active biller or service,
  - **When** they deactivate it,
  - **Then** the system prevents customers from initiating payments through it.

## FR-7 — Customer views biller catalog and required fields

- **Priority:** Must
- **User story:** As a customer, I want to browse the available billers and view their services and required payment information, so that I can select appropriate service and prepare my bill payment.
- **Acceptance criteria:**
- *Scenario 1: View available billers*
  - **Given** a logged-in customer,
  - **When** they access the billers list,
  - **Then** the system displays a list of active billers.
- *Scenario 2: View biller services*
  - **Given** a logged-in customer and an active biller,
  - **When** the customer selects a biller and one of its active services,
  - **Then** the system displays the service details and information required to make a payment.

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

### FR-15: Support at least three differently formatted billers
- **Priority:** Must
- **Original requirement:** The system supports at least 3 billers with different formats (ElectroCo, AquaCo, TopUpNet); NetCo batch is optional.
- **Module:** Biller Catalog and Biller Integration
- **User Story:** As a customer, I want to pay through ElectroCo, AquaCo, or TopUpNet, so that the system supports multiple bill types and protocols.
- **Acceptance Criteria:**
  - **Scenario 1 (ElectroCo REST/JSON):**
    - **Given** ElectroCo is active and the payment is for electricity
    - **When** the payment is sent through the ElectroCo adapter
    - **Then** the adapter sends and receives REST/JSON and maps the response to the normalized payment lifecycle.
  - **Scenario 2 (AquaCo SOAP-style XML):**
    - **Given** AquaCo is active and the payment is for water
    - **When** the payment is sent through the AquaCo adapter
    - **Then** the adapter exchanges SOAP-style XML over HTTP and maps successful and refused responses to normalized results.
  - **Scenario 3 (TopUpNet asynchronous callback):**
    - **Given** TopUpNet accepts a mobile top-up
    - **When** TopUpNet first returns `accepted` and later calls the callback URL
    - **Then** the payment changes to Completed or Failed according to `success` or `failed`, and a duplicate callback has no second financial effect.
  - **Boundary/failure:**
    - **Given** a biller is inactive or unavailable
    - **When** a payment selects that biller
    - **Then** no funds are held and a clear biller-unavailable rejection is returned.
- **Dependencies:** FR-6, FR-7, FR-9, FR-11, FR-12, FR-13, and FR-14.

### FR-16: Apply configured fee and promotion rules
- **Priority:** Must
- **Original requirement:** Fees follow the rules in section 2.6, including the promotion period.
- **Module:** Fees and Commissions
- **User Story:** As a customer, I want the correct configured fee and promotion shown before payment, so that I know the exact amount to be charged.
- **Acceptance Criteria:**
  - **Scenario 1 (Fixed fees):**
    - **Given** a payment is for electricity or water
    - **When** the fee outside promotion is calculated
    - **Then** the fee is exactly 2.50 EGP.
  - **Scenario 2 (Mobile fee):**
    - **Given** a mobile top-up amount
    - **When** the fee is calculated
    - **Then** the fee is 1.5% of the amount with a minimum of 1 EGP.
  - **Scenario 3 (Internet boundaries):**
    - **Given** an internet payment amount is exactly 200 EGP
    - **When** the fee is calculated
    - **Then** the fee is 2 EGP; above 200 EGP, the fee is 4 EGP.
  - **Scenario 4 (Promotion):**
    - **Given** one configured biller has an active promotion period
    - **When** that biller is paid during the inclusive configured period
    - **Then** the fee is 0 EGP; outside the period or for another biller, the normal fee applies.
  - **Failure:** Missing or invalid configuration must fail before funds are held and must be audited.
- **Dependencies:** FR-8, FR-9, FR-12, and FR-24. All money calculations use exact decimal types.

### FR-17: Agent-assisted payment and commission
- **Priority:** Should
- **Original requirement:** An agent can pay on behalf of a customer and earns commission.
- **Module:** Accounts and Wallet and Fees and Commissions
- **User Story:** As an agent, I want to pay a customer's bill and receive commission after completion, so that assisted payments are financially recorded.
- **Acceptance Criteria:**
  - **Scenario 1 (Authorized agent payment):**
    - **Given** an active agent is authorized and identifies an eligible customer
    - **When** the agent submits the payment
    - **Then** the customer's wallet is held and charged and the payment records both agent and customer identities.
  - **Scenario 2 (Commission at completion):**
    - **Given** an agent-assisted payment has a non-zero service fee
    - **When** the payment reaches Completed
    - **Then** exactly 40% of the service fee is credited to the agent wallet.
  - **Boundary/failure:**
    - **Given** the service fee is 0 during promotion
    - **When** the payment completes
    - **Then** the commission is 0 EGP.
  - **Failure:** No commission is credited for Rejected, Failed, Unknown, or Refunded payments.
- **Dependencies:** FR-1, FR-2, FR-5, FR-9, FR-11, FR-12, FR-16, and FR-18.

### FR-18: Reject payments outside single-payment or daily limits
- **Priority:** Must
- **Original requirement:** Payments above the single-payment limit or the daily limit are rejected with a clear reason.
- **Module:** Fraud Checks
- **User Story:** As a customer, I want payments outside my permitted limits rejected clearly, so that I know which limit applies.
- **Acceptance Criteria:**
  - **Scenario 1 (Minimum boundary):**
    - **Given** a valid account and sufficient funds
    - **When** the payment amount is exactly 5 EGP
    - **Then** the single-payment minimum check passes.
  - **Scenario 2 (Maximum boundary):**
    - **Given** a valid account and enough remaining daily capacity
    - **When** the payment amount is exactly 10,000 EGP
    - **Then** the single-payment maximum check passes.
  - **Scenario 3 (Basic daily limit):**
    - **Given** a basic account
    - **When** accepted counted payments would exceed 5,000 EGP in the configured day
    - **Then** the payment is Rejected with the remaining limit and clear reason.
  - **Scenario 4 (Verified daily limit):**
    - **Given** a verified account
    - **When** accepted counted payments would exceed 30,000 EGP in the configured day
    - **Then** the payment is Rejected with the verified limit and clear reason.
  - **Failure:** Amount below 5 EGP or above 10,000 EGP is Rejected before a hold or biller call.
- **Dependencies:** FR-1, FR-2, FR-3, FR-5, FR-9, FR-11, and FR-12.

### FR-19: Apply velocity block
- **Priority:** Should
- **Original requirement:** More than 5 payments in 60 seconds blocks the account for 10 minutes.
- **Module:** Fraud Checks
- **User Story:** As PayLink Security, I want an account to be blocked after excessive payment velocity, so that bursts are contained.
- **Acceptance Criteria:**
  - **Scenario 1 (Five payments):**
    - **Given** five qualifying payments have occurred in the same rolling 60-second window
    - **When** the fifth payment is checked
    - **Then** no automatic block is created.
  - **Scenario 2 (Sixth payment):**
    - **Given** more than five qualifying payments have occurred in the rolling 60-second window
    - **When** another payment is submitted
    - **Then** the account receives an automatic block for 10 minutes and the payment is Rejected with a velocity reason.
  - **Boundary:** Exactly 60 seconds outside the window or after the 10-minute block expires must not continue the same block.
  - **Failure:** Concurrent velocity checks must produce one consistent block decision and must not bypass the sixth-payment rule.
- **Dependencies:** FR-9, FR-18, FR-21, and FR-25.

### FR-20: Support search payment by reference
- **Priority:** Must
- **Original requirement:** A support employee can search a payment by reference and see its full history.
- **Module:** Payment Processing and Reconciliation
- **User Story:** As a support employee, I want to search an exact payment reference and view its complete history, so that I can investigate a payment.
- **Acceptance Criteria:**
  - **Scenario 1 (Search succeeds):**
    - **Given** an authorized support employee enters an existing exact payment reference
    - **When** the search is performed
    - **Then** only that payment and all permitted lifecycle, hold, biller, retry, callback, refund, and audit events are returned in chronological order.
  - **Scenario 2 (Unknown payment):**
    - **Given** a payment is in Unknown
    - **When** support views its history
    - **Then** the response shows held funds and retry/reconciliation status and confirms that no automatic refund occurred.
  - **Failure:** A nonexistent reference or partial match returns not found; a caller without support authorization returns forbidden.
- **Dependencies:** FR-11, FR-13, FR-14, FR-25, authentication, and authorization.

### FR-21: Support block and unblock accounts
- **Priority:** Should
- **Original requirement:** A support employee can block and unblock an account.
- **Module:** Accounts and Wallet and Fraud Checks
- **User Story:** As a support employee, I want to block or unblock an account with a reason, so that suspicious accounts can be managed safely.
- **Acceptance Criteria:**
  - **Scenario 1 (Block):**
    - **Given** an authorized support employee identifies an active account
    - **When** the employee submits a block with a reason
    - **Then** new payments are blocked and the action is audited.
  - **Scenario 2 (Unblock):**
    - **Given** a support-blocked account
    - **When** an authorized employee submits an unblock with a reason
    - **Then** the support block is removed and the action is audited.
  - **Failure/authorization:** A caller without support authorization cannot change account state.
  - **Boundary:** Removing a support block must not remove a separate automatic velocity block while that block is active.
- **Dependencies:** FR-1, FR-2, FR-19, FR-25, authentication, and authorization.

### FR-22: Payment Completion & Failure Notifications
- **Priority:** Must
- **Module:** Notifications
- **User Story:** As a customer, I want to receive an SMS and a push notification when my bill payment succeeds or fails, so that I immediately know the status of my money.
- **Acceptance Criteria:**
  - **Scenario 1 (Payment Completed):**
    - **Given** a customer has initiated a bill payment and the biller confirms it
    - **When** the payment transitions to `Completed`
    - **Then** the system sends both an SMS receipt and a push notification containing the payment reference, biller name, and total amount.
  - **Scenario 2 (Payment Failed):**
    - **Given** a biller refuses a payment with an error code
    - **When** the payment transitions to `Failed` and the hold is released
    - **Then** the system sends both an SMS and a push notification stating the clear failure reason.

### FR-23: falied SMS/email retries 3 times
- **Priority:** Should
- **Module:** Notifications
- **User Story:** AS a customer I want failed SMS or email retried Automatically without blocking 
- **Acceptance Criteria:**
  - **Scenario 1 (All 3 retries failed):**
    - **Given** SMS/email is down when a notification is triggered
    - **When** the System attempts delivery and all 3 retries fail
    - **Then** The Notification is marked 'Undelivered' and The payment still 'Completed'
  - **Scenario 2 (Retry Succeeds Before Limit):**
    - **Given** an SMS or email notification fails on the first delivery attempt
    - **When** the notification service retries and the provider accepts the message on the 2nd attempt
    - **Then** the notification is marked as `delivered` and no further retries are made.
### FR-24: Edit Fees and Limits Without Redeploying
- **Priority:** Should
- **Module:** Fees and Commissions
- **User Story:** As an admin, I want to change fee and limit numbers without restarting or redeploying the system, so that new rules work right away.
- **Acceptance Criteria:**
  - **Scenario 1 (Edit Succeeds):**
    - **Given** the electricity fee is currently `2.50 EGP`
    - **When** the admin changes the electricity fee to `3.00 EGP` and saves
    - **Then** the new fee is used on the next payment right away without redeploying, and the change is saved in the audit log.
  - **Scenario 2 (Edit Fails — Wrong Number):**
    - **Given** the admin is editing a fee or limit value
    - **When** the admin enters a wrong number (like `-5 EGP`)
    - **Then** the system rejects the change, shows an error message, and keeps the old value.
### FR-25: Audit Log for Money Movements and Admin Actions
- **Priority:** Must
- **Module:** Accounts and Wallet / Payment Processing
- **User Story:** As an admin, I want the system to automatically save every money movement and admin action in an audit log, so that we can track who did what, when, and why.
- **Acceptance Criteria:**
  - **Scenario 1 (Money Movement Logged):**
    - **Given** a customer pays a bill or tops up their wallet
    - **When** the money movement happens in the ledger
    - **Then** the system automatically writes an audit log record showing who did it, the exact time, the amount, and why.
  - **Scenario 2 (Admin Action Logged):**
    - **Given** an admin is logged into PayLink
    - **When** the admin edits a fee, changes a limit, or disables a biller
    - **Then** the system automatically writes an audit log record showing which admin made the change, when, and what changed.
### FR-26: Daily reports 
- **Priority:** Should
- **Module:** Producing Reports
- **User Story:** As a system I should produce reports daily from files
- **Acceptance Criteria:**
  - **Scenario 1 (Successfully producing):**
    - **Given** a biller send its daily settelement file to plsylink
    - **When** The system compares it with the payment records
    - **Then** the system creates the daily report
  - **Scenario 2 (Failed to produce):**
    - **Given** payment link marked as 'Failed'
    - **When** the system runs the daily reconciliation
    - **Then** flagged report for support to review
### FR-27: Requesting for refunding
- **Priority:** Could
- **Module:** Reciving request a refund
- **User Story:** As a customer I could be able to ask for knowing  successfully payment by reciving a refund of completed payment
- **Acceptance Criteria:**
  - **Scenario 1 (Suppot Approves Refund):**
    - **Given** a customer has completed a payment and sumbit refund
    - **When** a support employee review and approves the request
    - **Then**  success for returning the money
  - **Scenario 2 (support reject Refund):**
    - **Given** a customer has completed a payment and sumbit refund
    - **When** a support employee review and arejects the request
    - **Then** No money is returned
### FR-28: View Total Payments&fees
- **Priority:** Could
- **Module:** View daily transactions
- **User Story:** As an admin I can view daily customers Transactions and payments
- **Acceptance Criteria:**
  - **Scenario 1 (Succeefully View):**
    - **Given** payments were processed during the day
    - **When** the admin can view it in categoeies(fees,commissions) or failures
    - **Then** The system shows the total payments,total fees earned and toal commission
  - **Scenario 2 (No payments is sleceted):**
    - **Given** No payments for this day
    - **When** the admin opens the daily summary view and see nothing
    - **Then** the system display '0' for all totals without errors

## Non-functional requirements

  **NFR-1: Correctness**
  **The system shall maintain a non-negative balance for every customer account and process each logical payment at most once, with zero violations during concurrency and duplicate payment tests.**
  
  **NFR-2: Performance**
  **The system shall sustain a throughput of at least 100 payments per second for 60 consecutive seconds when tested against mock billers.**

  **NFR-3: Resilience**
  **During a biller outage, the system shall continue processing valid payments to all other available billers, with zero payment failures attributable to the unavailable biller.**
  
  **NFR-4: Modifiability**
  **Adding support for a new biller shall require changes only to the Biller Integration module and its associated configuration files, with zero modifications to other modules.**
  
  **NFR-5: Auditability**
  **The system shall generate an audit record for 100% of money movements, containing the initiating actor, sender, receiver, timestamp, and purpose of the movement.**
  
  **NFR-6: Testability**
  **The automated test suite shall achieve at least 70% line coverage of the domain logic, as measured by the CI pipeline.**

## Ambiguities, questions, and team decisions

| Question / ambiguity | Decision | Rationale | Owner / date |
| --- | --- | --- | --- |
| TODO | TODO | TODO | TODO |
