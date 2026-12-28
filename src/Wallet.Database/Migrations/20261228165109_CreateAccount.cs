using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Wallet.Database.Migrations;

/// <summary>
/// The one account store, for Holders and Operators alike (ADR 0011). Its rules are explicit
/// SQL (ADR 0013), so they hold for every writer, the owner role included:
/// the kind is one of two and never changes, the name follows the Username rule in
/// lowercase and is unique across both kinds, and only a Holder has a Display Name.
/// The restricted role may read, insert and update accounts, never delete one: v1 never
/// deletes an account. There is no column for an email address or a phone number (BRD 3.1),
/// and no column takes its value from the database's clock (ADR 0014).
/// </summary>
public partial class CreateAccount : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "account",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                kind = table.Column<string>(type: "text", nullable: false),
                display_name = table.Column<string>(type: "text", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                user_name = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_account", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ux_account_user_name",
            table: "account",
            column: "user_name",
            unique: true);

        // The same rules as Username and DisplayName in Wallet.Accounts. A name is stored in
        // lowercase, so the unique index above is unique in any mix of capitals.
        // A Display Name may not hold a control character (U+0001 to U+001F, U+007F to
        // U+009F, which take in line feed, carriage return and next line) or a line or
        // paragraph separator (U+2028, U+2029), and is counted in characters, not bytes.
        // For any other kind the CASE gives NULL, which passes, so ck_account_kind alone
        // is the one that refuses it.
        migrationBuilder.Sql(
            """
            ALTER TABLE account
                ADD CONSTRAINT ck_account_kind CHECK (kind IN ('holder', 'operator')),
                ADD CONSTRAINT ck_account_user_name CHECK (user_name ~ '^[a-z0-9_]{3,20}$'),
                ADD CONSTRAINT ck_account_display_name CHECK (
                    CASE kind
                        WHEN 'holder' THEN display_name IS NOT NULL
                            AND char_length(display_name) BETWEEN 1 AND 50
                            AND display_name !~ '[\u0001-\u001f\u007f-\u009f\u2028\u2029]'
                        WHEN 'operator' THEN display_name IS NULL
                    END);
            """);

        // The kind is fixed at creation (ADR 0011). A trigger refuses the change, so it is
        // refused for the owner role too, not only for the role the app connects as.
        migrationBuilder.Sql(
            """
            CREATE FUNCTION account_kind_is_fixed() RETURNS trigger
                LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW.kind IS DISTINCT FROM OLD.kind THEN
                    RAISE EXCEPTION 'The kind of account % cannot change.', OLD.id
                        USING ERRCODE = 'integrity_constraint_violation',
                              CONSTRAINT = 'tr_account_kind_is_fixed';
                END IF;
                RETURN NEW;
            END
            $$;

            CREATE TRIGGER tr_account_kind_is_fixed
                BEFORE UPDATE ON account
                FOR EACH ROW
                EXECUTE FUNCTION account_kind_is_fixed();
            """);

        migrationBuilder.Sql(
            """
            GRANT SELECT, INSERT, UPDATE ON account TO wallet_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Dropping the table drops its trigger, its constraints and its grants with it.
        migrationBuilder.DropTable(
            name: "account");

        migrationBuilder.Sql(
            """
            DROP FUNCTION account_kind_is_fixed();
            """);
    }
}
