CREATE TABLE paylink_technical.outbox (
    item_key text PRIMARY KEY,
    contract_name text NOT NULL,
    schema_version integer NOT NULL CHECK (schema_version > 0),
    message jsonb NOT NULL,
    available_at timestamptz NOT NULL,
    max_attempts integer NOT NULL CHECK (max_attempts > 0),
    retry_delay interval NOT NULL CHECK (retry_delay > interval '0'),
    attempts integer NOT NULL DEFAULT 0 CHECK (attempts BETWEEN 0 AND max_attempts),
    status smallint NOT NULL DEFAULT 0 CHECK (status BETWEEN 0 AND 3),
    lease_token uuid,
    lease_until timestamptz,
    last_failure text,
    CHECK ((lease_token IS NULL) = (lease_until IS NULL)),
    CHECK (status = 0 OR lease_token IS NULL)
);

CREATE INDEX outbox_due
    ON paylink_technical.outbox (available_at, item_key)
    WHERE status = 0;

CREATE TABLE paylink_technical.jobs
    (LIKE paylink_technical.outbox INCLUDING ALL);

CREATE TABLE paylink_technical.inbox (
    consumer_id text NOT NULL,
    event_id uuid NOT NULL,
    processed_at timestamptz NOT NULL,
    PRIMARY KEY (consumer_id, event_id)
);
