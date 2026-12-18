CREATE SCHEMA audit;

CREATE TABLE audit.audit_logs (
    audit_id uuid PRIMARY KEY,
    category text NOT NULL,
    actor_account_id uuid,
    actor_role text NOT NULL,
    action text NOT NULL,
    target_type text,
    target_id text,
    payment_reference text,
    occurred_at_utc timestamptz NOT NULL,
    reason text,
    correlation_id text,
    financial_transaction_id uuid,
    movement_id uuid,
    initiating_actor_account_id uuid,
    initiating_actor_role text,
    sender_account_id uuid,
    sender_account_type text,
    receiver_account_id uuid,
    receiver_account_type text,
    amount numeric(18,2),
    currency text,
    purpose text,
    before_snapshot jsonb,
    after_snapshot jsonb
);

CREATE INDEX audit_logs_target_history
    ON audit.audit_logs (target_type, target_id, occurred_at_utc DESC, audit_id DESC);

CREATE INDEX audit_logs_payment_reference_history
    ON audit.audit_logs (payment_reference, occurred_at_utc DESC, audit_id DESC);
