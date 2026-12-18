CREATE SCHEMA IF NOT EXISTS payments;

CREATE TABLE payments.payment (
    reference text PRIMARY KEY,
    payer_account_id uuid NOT NULL,
    biller_id uuid NOT NULL,
    service_id uuid NOT NULL,
    status integer NOT NULL,
    created_at timestamptz NOT NULL,
    sent_at timestamptz,
    data jsonb NOT NULL
);
CREATE INDEX payment_by_payer ON payments.payment (payer_account_id, created_at DESC, reference DESC);
CREATE INDEX payment_by_biller ON payments.payment (biller_id, sent_at, reference);

CREATE TABLE payments.payment_event (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    reference text NOT NULL REFERENCES payments.payment (reference),
    version bigint NOT NULL,
    status integer NOT NULL,
    type text NOT NULL,
    occurred_at timestamptz NOT NULL,
    actor_account_id uuid,
    actor_role integer NOT NULL,
    detail text NOT NULL
);
CREATE INDEX payment_event_by_reference ON payments.payment_event (reference, id);

CREATE TABLE payments.payment_request_key (
    idempotency_key text PRIMARY KEY,
    initiator uuid NOT NULL,
    fingerprint text NOT NULL,
    reference text NOT NULL
);
