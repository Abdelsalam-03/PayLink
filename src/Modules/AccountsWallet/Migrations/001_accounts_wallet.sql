CREATE SCHEMA IF NOT EXISTS accounts_wallet;

CREATE TABLE accounts_wallet.accounts (
    account_id uuid PRIMARY KEY,
    role text NOT NULL CHECK (role IN ('Customer', 'Agent', 'Support', 'Administrator')),
    display_name text NOT NULL,
    mobile_number text NOT NULL UNIQUE,
    password_hash text NOT NULL,
    is_active boolean NOT NULL,
    is_blocked boolean NOT NULL DEFAULT false,
    verification_level text NOT NULL CHECK (verification_level IN ('Unverified', 'Basic', 'Verified')),
    mobile_verified boolean NOT NULL,
    daily_limit numeric(18,2) NOT NULL CHECK (daily_limit >= 0),
    push_contact_reference text,
    protected_contact_reference text,
    mobile_code_hash text,
    mobile_code_expires_at_utc timestamptz,
    mobile_code_attempts integer NOT NULL DEFAULT 0 CHECK (mobile_code_attempts >= 0),
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    created_at_utc timestamptz NOT NULL,
    CHECK ((mobile_code_hash IS NULL) = (mobile_code_expires_at_utc IS NULL))
);

CREATE TABLE accounts_wallet.wallets (
    wallet_id uuid PRIMARY KEY,
    owner_account_id uuid NOT NULL UNIQUE REFERENCES accounts_wallet.accounts(account_id),
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0)
);

CREATE TABLE accounts_wallet.wallet_operations (
    operation_key text PRIMARY KEY,
    operation_type text NOT NULL,
    request_hash text NOT NULL,
    transaction_id uuid NOT NULL,
    correlation_id text NOT NULL,
    result jsonb,
    created_at_utc timestamptz NOT NULL
);

CREATE TABLE accounts_wallet.ledger_entries (
    entry_id uuid PRIMARY KEY,
    transaction_id uuid NOT NULL,
    movement_id uuid NOT NULL,
    operation_key text NOT NULL,
    entry_sequence smallint NOT NULL CHECK (entry_sequence >= 0),
    wallet_id uuid REFERENCES accounts_wallet.wallets(wallet_id),
    financial_account_id uuid NOT NULL,
    account_type text NOT NULL CHECK (
        account_type IN ('WalletAvailable', 'WalletHeld', 'BillerPayable', 'FeeRevenue', 'FundingClearing')),
    debit_amount numeric(18,2) NOT NULL CHECK (debit_amount >= 0),
    credit_amount numeric(18,2) NOT NULL CHECK (credit_amount >= 0),
    payment_reference text,
    purpose text NOT NULL,
    occurred_at_utc timestamptz NOT NULL,
    actor_account_id uuid,
    actor_role text NOT NULL,
    actor_correlation_id text NOT NULL,
    actor_original_initiator_account_id uuid,
    actor_original_initiator_role text,
    sender_financial_account_id uuid NOT NULL,
    sender_financial_account_type text NOT NULL,
    receiver_financial_account_id uuid NOT NULL,
    receiver_financial_account_type text NOT NULL,
    amount numeric(18,2) NOT NULL CHECK (amount > 0),
    resulting_status text NOT NULL,
    UNIQUE (operation_key, entry_sequence),
    CHECK ((debit_amount = 0) <> (credit_amount = 0)),
    CHECK ((account_type IN ('WalletAvailable', 'WalletHeld')) = (wallet_id IS NOT NULL))
);

CREATE INDEX ledger_entries_wallet_history
    ON accounts_wallet.ledger_entries (wallet_id, occurred_at_utc DESC, movement_id DESC);

CREATE INDEX ledger_entries_payment_history
    ON accounts_wallet.ledger_entries (payment_reference, occurred_at_utc DESC, movement_id DESC);

CREATE TABLE accounts_wallet.wallet_holds (
    hold_id uuid PRIMARY KEY,
    payment_reference text NOT NULL UNIQUE,
    wallet_id uuid NOT NULL REFERENCES accounts_wallet.wallets(wallet_id),
    amount numeric(18,2) NOT NULL CHECK (amount > 0),
    status text NOT NULL CHECK (status IN ('Held', 'Captured', 'Released')),
    operation_key text NOT NULL UNIQUE,
    created_at_utc timestamptz NOT NULL,
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0)
);

CREATE TABLE accounts_wallet.verification_requests (
    verification_request_id uuid PRIMARY KEY,
    account_id uuid NOT NULL REFERENCES accounts_wallet.accounts(account_id),
    protected_document_reference text NOT NULL,
    status text NOT NULL CHECK (status IN ('Pending', 'Approved', 'Rejected')),
    reason text,
    created_at_utc timestamptz NOT NULL,
    reviewed_at_utc timestamptz,
    reviewed_by_account_id uuid
);

CREATE UNIQUE INDEX verification_requests_one_pending_per_account
    ON accounts_wallet.verification_requests (account_id)
    WHERE status = 'Pending';

CREATE TABLE accounts_wallet.access_sessions (
    token_hash text PRIMARY KEY,
    account_id uuid NOT NULL REFERENCES accounts_wallet.accounts(account_id),
    expires_at_utc timestamptz NOT NULL,
    created_at_utc timestamptz NOT NULL
);
