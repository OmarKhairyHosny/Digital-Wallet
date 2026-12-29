using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wallet.Database.Migrations;

/// <summary>
/// Where a password's hash is kept: Identity's hash, never the password itself (ADR 0010).
/// It may be empty, since an Operator sets a password only at first sign-in. The restricted
/// role's grants on <c>account</c> are for the whole table, so they take in the new column.
/// </summary>
public partial class AddAccountPasswordHash : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "password_hash",
            table: "account",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "password_hash",
            table: "account");
    }
}
