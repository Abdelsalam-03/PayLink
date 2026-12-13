namespace PayLink.Integration.Infrastructure;

internal static class IntegrationRecoveryMigration
{
    internal const string Sql = """
        CREATE TABLE integration.recovery_episodes (
            payment_reference text NOT NULL REFERENCES integration.execution_claims (payment_reference),
            unknown_since_utc timestamptz NOT NULL,
            active boolean NOT NULL DEFAULT true,
            PRIMARY KEY (payment_reference, unknown_since_utc)
        );

        CREATE TABLE integration.status_attempts (
            payment_reference text NOT NULL,
            unknown_since_utc timestamptz NOT NULL,
            slot smallint NOT NULL CHECK (slot BETWEEN 1 AND 3),
            evidence_id uuid NOT NULL UNIQUE,
            started_at_utc timestamptz NOT NULL,
            observed boolean NOT NULL DEFAULT false,
            PRIMARY KEY (payment_reference, unknown_since_utc, slot),
            FOREIGN KEY (payment_reference, unknown_since_utc)
                REFERENCES integration.recovery_episodes (payment_reference, unknown_since_utc)
        );

        CREATE TABLE integration.confirmation_deadline_observations (
            payment_reference text PRIMARY KEY REFERENCES integration.execution_claims (payment_reference),
            evidence_id uuid NOT NULL UNIQUE
        );
        """;
}
