using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wallet.Database.Migrations;

/// <summary>
/// The sign-in lock (ADR 0010): how many wrong passwords in a row an account has had, and
/// when the lock they caused ends. The app writes both by its own clock, never the
/// database's (ADR 0014), and sets the count back to zero when a lock starts, so it is
/// never more than four. The restricted role's grants on <c>account</c> are for the whole
/// table, so they take in the new columns.
/// </summary>
public partial class AddAccountSignInLock : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "access_failed_count",
            table: "account",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "lockout_end",
            table: "account",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.Sql(
            """
            ALTER TABLE account
                ADD CONSTRAINT ck_account_access_failed_count CHECK (access_failed_count BETWEEN 0 AND 4);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE account DROP CONSTRAINT ck_account_access_failed_count;");

        migrationBuilder.DropColumn(
            name: "access_failed_count",
            table: "account");

        migrationBuilder.DropColumn(
            name: "lockout_end",
            table: "account");
    }
}
