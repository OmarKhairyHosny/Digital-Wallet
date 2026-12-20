using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wallet.Database.Migrations;

/// <summary>
/// The restricted role the running app connects as, so the database's protections are
/// permissions and not promises (ADR 0013). It may read and write data it is granted,
/// and it owns nothing, so it cannot create, alter, or drop structure.
/// </summary>
public partial class CreateRestrictedAppRole : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // A role belongs to the whole server, not to one database, so another database on
        // the same server may already have created it, even at this very moment: the tests
        // migrate many databases side by side. Creating it needs CREATEROLE, not superuser.
        // It gets no password here; `Wallet.Admin migrate` sets one from the environment.
        migrationBuilder.Sql(
            """
            DO $$
            BEGIN
                IF NOT EXISTS (SELECT FROM pg_catalog.pg_roles WHERE rolname = 'wallet_app') THEN
                    BEGIN
                        CREATE ROLE wallet_app
                            LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
                    EXCEPTION
                        WHEN duplicate_object OR unique_violation THEN
                            NULL;
                    END;
                END IF;
            END
            $$;
            """);

        // Grants belong to this database, so they are made every time, whether or not the
        // role was created above. Nobody but the owner may create in the public schema
        // (PostgreSQL's default since version 15, stated here so it does not rest on a default).
        migrationBuilder.Sql(
            """
            REVOKE CREATE ON SCHEMA public FROM PUBLIC;
            GRANT USAGE ON SCHEMA public TO wallet_app;

            -- So the app can tell, at start, whether the database was migrated at all.
            GRANT SELECT ON "__EFMigrationsHistory" TO wallet_app;

            GRANT SELECT, INSERT, UPDATE, DELETE ON compatibility_probe TO wallet_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The role stays: other databases on the same server may still use it.
        migrationBuilder.Sql(
            """
            REVOKE SELECT, INSERT, UPDATE, DELETE ON compatibility_probe FROM wallet_app;
            REVOKE SELECT ON "__EFMigrationsHistory" FROM wallet_app;
            REVOKE USAGE ON SCHEMA public FROM wallet_app;
            """);
    }
}
