using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wallet.Database.Migrations;

/// <summary>
/// Changing the authenticator app (story 30, ADR 0010). While a change waits to be
/// confirmed, the account keeps the new app's secret beside the old one, encrypted with Data
/// Protection as the old one is; null when no change waits. The restricted role's grants on
/// <c>account</c> are for the whole table, so they take in the new column.
/// </summary>
public partial class AddPendingAuthenticatorSecret : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "pending_authenticator_secret",
            table: "account",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "pending_authenticator_secret",
            table: "account");
    }
}
