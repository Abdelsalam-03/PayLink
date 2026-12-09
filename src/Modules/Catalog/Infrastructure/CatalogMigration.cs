namespace PayLink.Catalog.Infrastructure;

internal static class CatalogMigration
{
    internal const string Sql = """
        CREATE SCHEMA catalog;
        CREATE SEQUENCE catalog.version_sequence AS bigint;
        CREATE SEQUENCE catalog.schema_version_sequence AS bigint;

        CREATE TABLE catalog.billers (
            biller_id uuid PRIMARY KEY,
            name text NOT NULL CHECK (btrim(name) <> ''),
            is_active boolean NOT NULL,
            version bigint NOT NULL DEFAULT nextval('catalog.version_sequence') CHECK (version > 0)
        );

        CREATE TABLE catalog.services (
            biller_id uuid NOT NULL REFERENCES catalog.billers (biller_id),
            service_id uuid NOT NULL,
            name text NOT NULL CHECK (btrim(name) <> ''),
            is_active boolean NOT NULL,
            minimum_principal numeric NOT NULL CHECK (minimum_principal >= 0 AND minimum_principal = round(minimum_principal, 2)),
            maximum_principal numeric NOT NULL CHECK (maximum_principal >= minimum_principal AND maximum_principal = round(maximum_principal, 2)),
            input_schema jsonb NOT NULL CHECK (jsonb_typeof(input_schema) = 'object'),
            schema_version bigint NOT NULL DEFAULT nextval('catalog.schema_version_sequence') CHECK (schema_version > 0),
            version bigint NOT NULL DEFAULT nextval('catalog.version_sequence') CHECK (version > 0),
            PRIMARY KEY (biller_id, service_id)
        );
        """;
}
