# PayLink — Requirements Pack

## Problem summary

TODO: Summarize PayLink and the underlying payment problem in the team's own words.

## Stakeholders

TODO: Identify stakeholders, their responsibilities, and concerns.

## User stories and acceptance criteria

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

TODO: Document at least six measurable targets and verification methods (correctness, performance, resilience, modifiability, auditability, testability).

## Ambiguities, questions, and team decisions

| Question / ambiguity | Decision | Rationale | Owner / date |
| --- | --- | --- | --- |
| TODO | TODO | TODO | TODO |
