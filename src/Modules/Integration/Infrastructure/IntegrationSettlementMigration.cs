namespace PayLink.Integration.Infrastructure;

internal static class IntegrationSettlementMigration
{
    internal const string Sql = """
        CREATE TABLE integration.settlement_imports (
            import_id uuid PRIMARY KEY,
            biller_id uuid NOT NULL,
            cairo_day date NOT NULL,
            source_reference text NOT NULL CHECK (btrim(source_reference) <> ''),
            provider_file_id text NOT NULL CHECK (btrim(provider_file_id) <> ''),
            checksum text NOT NULL CHECK (length(checksum) = 64),
            is_complete boolean NOT NULL,
            is_verified boolean NOT NULL,
            received_at_utc timestamptz NOT NULL,
            row_count integer NOT NULL CHECK (row_count >= 0),
            UNIQUE (biller_id, cairo_day, provider_file_id)
        );

        CREATE TABLE integration.settlement_rows (
            import_id uuid NOT NULL REFERENCES integration.settlement_imports (import_id),
            source_row_id text COLLATE "C" NOT NULL CHECK (btrim(source_row_id) <> ''),
            payment_reference text NOT NULL CHECK (btrim(payment_reference) <> ''),
            principal numeric NOT NULL CHECK (principal >= 0 AND principal = round(principal, 2)),
            outcome text NOT NULL CHECK (outcome IN ('Confirmed', 'Refused')),
            received_at_utc timestamptz NOT NULL,
            PRIMARY KEY (import_id, source_row_id),
            UNIQUE (import_id, payment_reference)
        );
        """;
}
