using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Wallet.Database.Migrations;

/// <summary>
/// Sessions kept in the database (ADR 0010), so that deleting one ends access on the very
/// next request. A row holds the SHA-256 hash of its token, never the token, and its times
/// come from the app's clock (ADR 0014): no column takes its value from the database's clock.
/// Its rules are explicit SQL (ADR 0013): the hash has 32 bytes, and the time without use
/// never passes the total time. The restricted role may read, start, use and end sessions;
/// ending one deletes its row. An account with sessions cannot be deleted, and v1 never
/// deletes one.
/// </summary>
public partial class CreateSession : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "session",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                account_id = table.Column<long>(type: "bigint", nullable: false),
                token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                enrol_only = table.Column<bool>(type: "boolean", nullable: false),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                idle_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_session", x => x.id);
                table.ForeignKey(
                    name: "fk_session_account",
                    column: x => x.account_id,
                    principalTable: "account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_session_account_id",
            table: "session",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ux_session_token_hash",
            table: "session",
            column: "token_hash",
            unique: true);

        // The same limits as Session in Wallet.Accounts: a session never ends before it
        // started, and use never moves its time without use past its total time.
        migrationBuilder.Sql(
            """
            ALTER TABLE session
                ADD CONSTRAINT ck_session_token_hash CHECK (octet_length(token_hash) = 32),
                ADD CONSTRAINT ck_session_last_used_at CHECK (last_used_at >= started_at),
                ADD CONSTRAINT ck_session_ends_at CHECK (ends_at > started_at),
                ADD CONSTRAINT ck_session_idle_ends_at CHECK (idle_ends_at <= ends_at);
            """);

        migrationBuilder.Sql(
            """
            GRANT SELECT, INSERT, UPDATE, DELETE ON session TO wallet_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Dropping the table drops its constraints and its grants with it.
        migrationBuilder.DropTable(
            name: "session");
    }
}
