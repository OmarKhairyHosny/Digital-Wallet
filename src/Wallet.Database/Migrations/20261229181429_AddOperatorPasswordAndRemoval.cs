using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wallet.Database.Migrations;

/// <summary>
/// What the <c>Wallet.Admin</c> commands that create and remove an Operator need (stories 32,
/// 35 and 36). A password is kept only as the hash Identity's password hasher makes (ADR 0010),
/// with the time it stops being valid, by the app's clock (ADR 0014), and whether it must be
/// changed. A removed account keeps its row and its name, holds no password, stays removed,
/// and the database refuses it a session, for every writer (ADR 0013).
/// </summary>
public partial class AddOperatorPasswordAndRemoval : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "must_change_password",
            table: "account",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "password_expires_at",
            table: "account",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "password_hash",
            table: "account",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "removed_at",
            table: "account",
            type: "timestamp with time zone",
            nullable: true);

        // The same rules as Account in Wallet.Accounts: an end of validity and a change to
        // make both need a password, and a removed account has none.
        migrationBuilder.Sql(
            """
            ALTER TABLE account
                ADD CONSTRAINT ck_account_password_expires_at CHECK (password_expires_at IS NULL OR password_hash IS NOT NULL),
                ADD CONSTRAINT ck_account_must_change_password CHECK (NOT must_change_password OR password_hash IS NOT NULL),
                ADD CONSTRAINT ck_account_removed_at CHECK (removed_at IS NULL OR password_hash IS NULL);
            """);

        // Removal is for good: once set, removed_at never changes, for the owner role too.
        migrationBuilder.Sql(
            """
            CREATE FUNCTION account_removal_is_final() RETURNS trigger
                LANGUAGE plpgsql
            AS $$
            BEGIN
                IF OLD.removed_at IS NOT NULL AND NEW.removed_at IS DISTINCT FROM OLD.removed_at THEN
                    RAISE EXCEPTION 'Account % has been removed and stays removed.', OLD.id
                        USING ERRCODE = 'integrity_constraint_violation',
                              CONSTRAINT = 'tr_account_removal_is_final';
                END IF;
                RETURN NEW;
            END
            $$;

            CREATE TRIGGER tr_account_removal_is_final
                BEFORE UPDATE ON account
                FOR EACH ROW
                EXECUTE FUNCTION account_removal_is_final();
            """);

        // No session starts for a removed account. The row is locked FOR SHARE whatever its
        // state, and only then is removed_at tested: a filter on removed_at in the locking
        // query would be applied to the last committed copy before any lock, so it would not
        // wait for a removal in progress. Locked first, the row is read again in its newest
        // committed version once the removal ends (READ COMMITTED), so a session cannot slip
        // in while the removal ends the account's sessions.
        migrationBuilder.Sql(
            """
            CREATE FUNCTION session_account_is_not_removed() RETURNS trigger
                LANGUAGE plpgsql
            AS $$
            DECLARE
                account_removed_at timestamp with time zone;
            BEGIN
                SELECT removed_at INTO account_removed_at FROM account WHERE id = NEW.account_id FOR SHARE;
                IF account_removed_at IS NOT NULL THEN
                    RAISE EXCEPTION 'Account % has been removed and starts no session.', NEW.account_id
                        USING ERRCODE = 'integrity_constraint_violation',
                              CONSTRAINT = 'tr_session_account_is_not_removed';
                END IF;
                RETURN NEW;
            END
            $$;

            CREATE TRIGGER tr_session_account_is_not_removed
                BEFORE INSERT OR UPDATE OF account_id ON session
                FOR EACH ROW
                EXECUTE FUNCTION session_account_is_not_removed();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP TRIGGER tr_session_account_is_not_removed ON session;
            DROP FUNCTION session_account_is_not_removed();
            DROP TRIGGER tr_account_removal_is_final ON account;
            DROP FUNCTION account_removal_is_final();
            ALTER TABLE account
                DROP CONSTRAINT ck_account_password_expires_at,
                DROP CONSTRAINT ck_account_must_change_password,
                DROP CONSTRAINT ck_account_removed_at;
            """);

        migrationBuilder.DropColumn(
            name: "must_change_password",
            table: "account");

        migrationBuilder.DropColumn(
            name: "password_expires_at",
            table: "account");

        migrationBuilder.DropColumn(
            name: "password_hash",
            table: "account");

        migrationBuilder.DropColumn(
            name: "removed_at",
            table: "account");
    }
}
