using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Wallet.Database.Migrations;

/// <summary>
/// Enrolling an authenticator app (ADR 0010). The account gets the app's secret, encrypted
/// with Data Protection before the app stores it; whether enrolment is finished; and the
/// 30-second step of the last code accepted, so no code is used twice. Recovery codes get a
/// table of their own, holding only the SHA-256 hash of each code: 32 bytes, once per
/// account. Every time comes from the app's clock (ADR 0014). The restricted role's grants
/// on <c>account</c> are for the whole table, so they take in the new columns; it may read
/// and write recovery codes, and delete one when it is used.
/// </summary>
public partial class AddAuthenticatorEnrolment : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "authenticator_last_step",
            table: "account",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "authenticator_secret",
            table: "account",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "two_factor_enabled",
            table: "account",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "recovery_code",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                account_id = table.Column<long>(type: "bigint", nullable: false),
                code_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_recovery_code", x => x.id);
                table.ForeignKey(
                    name: "fk_recovery_code_account",
                    column: x => x.account_id,
                    principalTable: "account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ux_recovery_code_account_id_code_hash",
            table: "recovery_code",
            columns: new[] { "account_id", "code_hash" },
            unique: true);

        migrationBuilder.Sql(
            """
            ALTER TABLE account
                ADD CONSTRAINT ck_account_two_factor_enabled CHECK (NOT two_factor_enabled OR authenticator_secret IS NOT NULL);
            ALTER TABLE recovery_code
                ADD CONSTRAINT ck_recovery_code_code_hash CHECK (octet_length(code_hash) = 32);
            GRANT SELECT, INSERT, DELETE ON recovery_code TO wallet_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Dropping the table drops its constraints and its grants with it.
        migrationBuilder.Sql("ALTER TABLE account DROP CONSTRAINT ck_account_two_factor_enabled;");

        migrationBuilder.DropTable(
            name: "recovery_code");

        migrationBuilder.DropColumn(
            name: "authenticator_last_step",
            table: "account");

        migrationBuilder.DropColumn(
            name: "authenticator_secret",
            table: "account");

        migrationBuilder.DropColumn(
            name: "two_factor_enabled",
            table: "account");
    }
}
