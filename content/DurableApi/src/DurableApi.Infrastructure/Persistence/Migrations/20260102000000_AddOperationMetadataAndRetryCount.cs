using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DurableApi.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ImportDbContext))]
[Migration("20260102000000_AddOperationMetadataAndRetryCount")]
public sealed class AddOperationMetadataAndRetryCount : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.AddColumn<string>(
            name: "checksum_algorithm",
            table: "import_operations",
            type: "character varying(16)",
            maxLength: 16,
            nullable: false,
            defaultValue: "sha256");

        migrationBuilder.AddColumn<int>(
            name: "retry_count",
            table: "import_work_items",
            type: "integer",
            nullable: false,
            defaultValue: 0);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.DropColumn(name: "checksum_algorithm", table: "import_operations");
        migrationBuilder.DropColumn(name: "retry_count", table: "import_work_items");
    }
}
