# Member 1 — User Stories FR-1 through FR-7

> **DRAFT ONLY.** Complete the stories and acceptance criteria; open a PR. Member 2 will review and merge these into `docs/requirements.md`. The descriptions below are prompts, not finished user stories.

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
