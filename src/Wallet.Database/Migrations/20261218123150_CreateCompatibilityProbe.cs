using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Wallet.Database.Migrations;

/// <inheritdoc />
public partial class _20261218123150_CreateCompatibilityProbe : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "compatibility_probe",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                unique_key = table.Column<string>(type: "text", nullable: false),
                signed_value = table.Column<long>(type: "bigint", nullable: false),
                non_negative_value = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_compatibility_probe", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ux_compatibility_probe_unique_key",
            table: "compatibility_probe",
            column: "unique_key",
            unique: true);

        // Constraints are explicit SQL inside the migrations (ADR 0013).
        migrationBuilder.Sql(
            """
            ALTER TABLE compatibility_probe
                ADD CONSTRAINT ck_compatibility_probe_non_negative_value CHECK (non_negative_value >= 0);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "compatibility_probe");
    }
}
