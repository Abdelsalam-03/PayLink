CREATE SCHEMA notifications;

CREATE TABLE notifications.deliveries (
    delivery_id uuid PRIMARY KEY,
    reference_kind smallint NOT NULL,
    reference_value text NOT NULL,
    source_event_id uuid,
    channel smallint NOT NULL,
    recipient_account_id uuid,
    destination_ref text NOT NULL,
    template_key text NOT NULL,
    template_data jsonb NOT NULL,
    state smallint NOT NULL,
    attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    max_attempts integer NOT NULL CHECK (max_attempts > 0),
    safe_failure_reason text,
    created_at timestamptz NOT NULL,
    last_attempt_at timestamptz,
    UNIQUE (reference_kind, reference_value, channel, destination_ref)
);

CREATE INDEX ix_deliveries_reference
    ON notifications.deliveries (reference_kind, reference_value, delivery_id);

CREATE TABLE notifications.delivery_attempts (
    attempt_id uuid PRIMARY KEY,
    delivery_id uuid NOT NULL REFERENCES notifications.deliveries (delivery_id),
    attempt_number integer NOT NULL CHECK (attempt_number > 0),
    succeeded boolean NOT NULL,
    safe_failure_reason text,
    provider_reference text,
    attempted_at timestamptz NOT NULL,
    UNIQUE (delivery_id, attempt_number)
);
