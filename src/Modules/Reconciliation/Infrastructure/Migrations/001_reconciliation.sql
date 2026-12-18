CREATE SCHEMA reconciliation;

CREATE TABLE reconciliation.payment_projections (
    payment_reference text PRIMARY KEY,
    biller_id uuid NOT NULL,
    service_id uuid NOT NULL,
    principal numeric(18, 2) NOT NULL CHECK (principal >= 0),
    status smallint NOT NULL,
    aggregate_version bigint NOT NULL CHECK (aggregate_version > 0),
    updated_at timestamptz NOT NULL
);

CREATE TABLE reconciliation.settlement_imports (
    import_id uuid PRIMARY KEY,
    biller_id uuid NOT NULL,
    cairo_day date NOT NULL,
    checksum text NOT NULL,
    is_complete boolean NOT NULL,
    received_at timestamptz NOT NULL,
    compared_run_id uuid
);

CREATE INDEX ix_settlement_imports_uncompared_day
    ON reconciliation.settlement_imports (cairo_day)
    WHERE compared_run_id IS NULL;

CREATE TABLE reconciliation.runs (
    run_id uuid PRIMARY KEY,
    import_id uuid NOT NULL,
    biller_id uuid NOT NULL,
    cairo_day date NOT NULL,
    cutoff_utc timestamptz NOT NULL,
    completed_at timestamptz NOT NULL,
    is_evidence_complete boolean NOT NULL,
    discrepancy_count integer NOT NULL CHECK (discrepancy_count >= 0),
    UNIQUE (import_id, cutoff_utc)
);

CREATE INDEX ix_reconciliation_runs_order
    ON reconciliation.runs (completed_at DESC, run_id DESC);

CREATE TABLE reconciliation.discrepancies (
    discrepancy_id uuid PRIMARY KEY,
    run_id uuid NOT NULL REFERENCES reconciliation.runs (run_id),
    biller_id uuid NOT NULL,
    cairo_day date NOT NULL,
    payment_reference text NOT NULL,
    paylink_status smallint,
    paylink_principal numeric(18, 2),
    biller_status smallint,
    biller_principal numeric(18, 2),
    discrepancy_type smallint NOT NULL,
    evidence_id uuid,
    is_evidence_complete boolean NOT NULL,
    review_state smallint NOT NULL,
    reviewer_account_id uuid,
    review_reason text,
    reviewed_at timestamptz
);

CREATE INDEX ix_discrepancies_run_order
    ON reconciliation.discrepancies (run_id, discrepancy_id);
