# PayLink — Requirements Pack

## Problem summary

TODO: Summarize PayLink and the underlying payment problem in the team's own words.

## Stakeholders

TODO: Identify stakeholders, their responsibilities, and concerns.

## User stories and acceptance criteria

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
