namespace PayLink.Integration.Infrastructure;

internal static class IntegrationCallbackMigration
{
    internal const string Sql = """
        CREATE TABLE integration.callback_receipts (
            biller_id uuid NOT NULL,
            event_id text NOT NULL CHECK (btrim(event_id) <> ''),
            body_sha256 text NOT NULL,
            evidence_id uuid NOT NULL,
            payment_reference text NOT NULL REFERENCES integration.execution_claims (payment_reference),
            received_at_utc timestamptz NOT NULL,
            PRIMARY KEY (biller_id, event_id)
        );
        """;
}
