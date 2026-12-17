CREATE SCHEMA fees;

CREATE SEQUENCE fees.pricing_revision_seq START WITH 1 INCREMENT BY 1;

CREATE TABLE fees.fee_rules (
    rule_id uuid PRIMARY KEY,
    biller_id uuid NOT NULL,
    service_id uuid NOT NULL,
    rule_json jsonb NOT NULL,
    is_active boolean NOT NULL,
    version bigint NOT NULL CHECK (version > 0),
    revision bigint NOT NULL CHECK (revision > 0),
    updated_at timestamptz NOT NULL
);

CREATE UNIQUE INDEX ix_fee_rules_active_service
    ON fees.fee_rules (biller_id, service_id)
    WHERE is_active;

CREATE TABLE fees.promotions (
    biller_id uuid PRIMARY KEY,
    promotion_id uuid NOT NULL,
    starts_on date NOT NULL,
    ends_on_inclusive date NOT NULL,
    version bigint NOT NULL CHECK (version > 0),
    revision bigint NOT NULL CHECK (revision > 0),
    updated_at timestamptz NOT NULL,
    CHECK (starts_on <= ends_on_inclusive)
);

CREATE TABLE fees.agent_commissions (
    commission_id uuid PRIMARY KEY,
    payment_reference text NOT NULL UNIQUE,
    agent_account_id uuid NOT NULL,
    fee_base numeric(18, 2) NOT NULL CHECK (fee_base >= 0),
    agreed_rate numeric(9, 6) NOT NULL CHECK (agreed_rate >= 0 AND agreed_rate <= 1),
    amount numeric(18, 2) NOT NULL CHECK (amount >= 0),
    operation_key text NOT NULL UNIQUE,
    recorded_at timestamptz NOT NULL
);
