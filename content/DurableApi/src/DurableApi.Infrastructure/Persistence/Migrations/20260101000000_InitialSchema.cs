using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DurableApi.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ImportDbContext))]
[Migration("20260101000000_InitialSchema")]
public sealed class InitialSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.CreateTable(
            name: "import_operations",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                payload_sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                original_file_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                byte_length = table.Column<long>(type: "bigint", nullable: false),
                declared_row_count = table.Column<int>(type: "integer", nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                processed_rows = table.Column<int>(type: "integer", nullable: false),
                accepted_rows = table.Column<int>(type: "integer", nullable: false),
                rejected_rows = table.Column<int>(type: "integer", nullable: false),
                result_id = table.Column<Guid>(type: "uuid", nullable: true),
                error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                trace_parent = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                tombstone_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_import_operations", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "accepted_order_lines",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                row_number = table.Column<int>(type: "integer", nullable: false),
                sku = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                quantity = table.Column<int>(type: "integer", nullable: false),
                unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_accepted_order_lines", x => x.id);
                table.ForeignKey(
                    name: "FK_accepted_order_lines_import_operations_operation_id",
                    column: x => x.operation_id,
                    principalTable: "import_operations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "import_payloads",
            columns: table => new
            {
                operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                content = table.Column<byte[]>(type: "bytea", nullable: false),
                sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_import_payloads", x => x.operation_id);
                table.ForeignKey(
                    name: "FK_import_payloads_import_operations_operation_id",
                    column: x => x.operation_id,
                    principalTable: "import_operations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "import_row_errors",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                row_number = table.Column<int>(type: "integer", nullable: false),
                code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                message = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_import_row_errors", x => x.id);
                table.ForeignKey(
                    name: "FK_import_row_errors_import_operations_operation_id",
                    column: x => x.operation_id,
                    principalTable: "import_operations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "import_work_items",
            columns: table => new
            {
                operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                lease_owner = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                lease_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                lease_generation = table.Column<long>(type: "bigint", nullable: false),
                available_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_import_work_items", x => x.operation_id);
                table.ForeignKey(
                    name: "FK_import_work_items_import_operations_operation_id",
                    column: x => x.operation_id,
                    principalTable: "import_operations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_import_operations_expires_at",
            table: "import_operations",
            column: "expires_at");

        migrationBuilder.CreateIndex(
            name: "ux_import_operations_tenant_idempotency_key",
            table: "import_operations",
            columns: ["tenant_id", "idempotency_key"],
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_accepted_order_lines_operation_id",
            table: "accepted_order_lines",
            column: "operation_id");

        migrationBuilder.CreateIndex(
            name: "ux_accepted_order_lines_tenant_op_row",
            table: "accepted_order_lines",
            columns: ["tenant_id", "operation_id", "row_number"],
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_import_row_errors_operation_id",
            table: "import_row_errors",
            column: "operation_id");

        migrationBuilder.CreateIndex(
            name: "ux_import_row_errors_tenant_op_row",
            table: "import_row_errors",
            columns: ["tenant_id", "operation_id", "row_number"],
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_import_work_items_claim",
            table: "import_work_items",
            columns: ["state", "lease_expires_at", "available_at"]);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.DropTable(name: "accepted_order_lines");
        migrationBuilder.DropTable(name: "import_payloads");
        migrationBuilder.DropTable(name: "import_row_errors");
        migrationBuilder.DropTable(name: "import_work_items");
        migrationBuilder.DropTable(name: "import_operations");
    }
}
