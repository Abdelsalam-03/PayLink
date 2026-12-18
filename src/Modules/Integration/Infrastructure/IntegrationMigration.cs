namespace PayLink.Integration.Infrastructure;

internal static class IntegrationMigration
{
    internal const string Sql = """
        CREATE SCHEMA integration;

        CREATE TABLE integration.execution_claims (
            payment_reference text PRIMARY KEY CHECK (btrim(payment_reference) <> ''),
            claim_id uuid NOT NULL UNIQUE,
            intent_id uuid NOT NULL,
            biller_id uuid NOT NULL,
            service_id uuid NOT NULL,
            bill_reference text NOT NULL,
            principal numeric NOT NULL CHECK (principal >= 0 AND principal = round(principal, 2)),
            request_fingerprint text NOT NULL,
            actor jsonb NOT NULL,
            correlation_id text NOT NULL,
            dispatch_state text NOT NULL DEFAULT 'claimed'
                CHECK (dispatch_state IN ('claimed', 'started')),
            claimed_at_utc timestamptz NOT NULL,
            started_at_utc timestamptz NULL
        );

        CREATE TABLE integration.outcome_evidence (
            evidence_id uuid PRIMARY KEY,
            payment_reference text NOT NULL REFERENCES integration.execution_claims (payment_reference),
            claim_id uuid NOT NULL REFERENCES integration.execution_claims (claim_id),
            observation jsonb NOT NULL,
            received_at_utc timestamptz NOT NULL
        );

        CREATE INDEX outcome_evidence_payment_time
            ON integration.outcome_evidence (payment_reference, received_at_utc DESC, evidence_id DESC);
        """;
}
