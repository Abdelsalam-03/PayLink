CREATE SCHEMA IF NOT EXISTS fraud;

CREATE TABLE fraud.limit_policy (
    level integer PRIMARY KEY,
    minimum_principal numeric(18,2) NOT NULL CHECK (minimum_principal > 0),
    maximum_principal numeric(18,2) NOT NULL CHECK (maximum_principal >= minimum_principal),
    daily_total numeric(18,2) NOT NULL CHECK (daily_total > 0),
    version bigint NOT NULL
);
-- 1 = Basic, 2 = Verified. Unverified accounts have no policy and cannot pay.
INSERT INTO fraud.limit_policy VALUES (1, 5, 10000, 5000, 1), (2, 5, 10000, 30000, 1);

-- Daily usage is derived from reservations, so a release restores the original day.
CREATE TABLE fraud.limit_reservation (
    id uuid PRIMARY KEY,
    payment_reference text NOT NULL UNIQUE,
    payer_account_id uuid NOT NULL,
    cairo_day date NOT NULL,
    total numeric(18,2) NOT NULL CHECK (total >= 0),
    daily_limit numeric(18,2) NOT NULL,
    status integer NOT NULL,
    rule_version bigint NOT NULL
);
CREATE INDEX limit_reservation_usage ON fraud.limit_reservation (payer_account_id, cairo_day);

CREATE TABLE fraud.velocity_attempt (
    attempt_key text PRIMARY KEY,
    payer_account_id uuid NOT NULL,
    at_utc timestamptz NOT NULL
);
CREATE INDEX velocity_attempt_window ON fraud.velocity_attempt (payer_account_id, at_utc);

-- kind: 0 = support, 1 = automatic. The two are independent.
CREATE TABLE fraud.account_block (
    account_id uuid NOT NULL,
    kind integer NOT NULL,
    started_at timestamptz NOT NULL,
    expires_at timestamptz,
    reason text NOT NULL,
    PRIMARY KEY (account_id, kind)
);
