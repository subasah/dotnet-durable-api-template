using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

#nullable disable

namespace DurableApi.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ImportDbContext))]
internal sealed class ImportDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder
            .HasAnnotation("ProductVersion", "10.0.16")
            .HasAnnotation("Relational:MaxIdentifierLength", 63);

        NpgsqlModelBuilderExtensions.UseIdentityByDefaultColumns(modelBuilder);

        modelBuilder.Entity("DurableApi.Infrastructure.Persistence.Entities.AcceptedOrderLineEntity", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid").HasColumnName("id");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone").HasColumnName("created_at");
            b.Property<Guid>("OperationId").HasColumnType("uuid").HasColumnName("operation_id");
            b.Property<int>("Quantity").HasColumnType("integer").HasColumnName("quantity");
            b.Property<int>("RowNumber").HasColumnType("integer").HasColumnName("row_number");
            b.Property<string>("Sku").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("sku");
            b.Property<string>("TenantId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("tenant_id");
            b.Property<decimal>("UnitPrice").HasPrecision(18, 4).HasColumnType("numeric(18,4)").HasColumnName("unit_price");
            b.HasKey("Id");
            b.HasIndex("OperationId");
            b.HasIndex("TenantId", "OperationId", "RowNumber").IsUnique().HasDatabaseName("ux_accepted_order_lines_tenant_op_row");
            b.ToTable("accepted_order_lines", (string)null);
        });

        modelBuilder.Entity("DurableApi.Infrastructure.Persistence.Entities.ImportOperationEntity", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid").HasColumnName("id");
            b.Property<int>("AcceptedRows").HasColumnType("integer").HasColumnName("accepted_rows");
            b.Property<long>("ByteLength").HasColumnType("bigint").HasColumnName("byte_length");
            b.Property<string>("ChecksumAlgorithm").IsRequired().ValueGeneratedOnAdd().HasMaxLength(16).HasColumnType("character varying(16)").HasDefaultValue("sha256").HasColumnName("checksum_algorithm");
            b.Property<DateTimeOffset?>("CompletedAt").HasColumnType("timestamp with time zone").HasColumnName("completed_at");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone").HasColumnName("created_at");
            b.Property<int>("DeclaredRowCount").HasColumnType("integer").HasColumnName("declared_row_count");
            b.Property<string>("ErrorCode").HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("error_code");
            b.Property<DateTimeOffset?>("ExpiresAt").HasColumnType("timestamp with time zone").HasColumnName("expires_at");
            b.Property<string>("IdempotencyKey").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("idempotency_key");
            b.Property<string>("OriginalFileName").IsRequired().HasMaxLength(256).HasColumnType("character varying(256)").HasColumnName("original_file_name");
            b.Property<string>("PayloadSha256").IsRequired().HasMaxLength(64).HasColumnType("character(64)").IsFixedLength().HasColumnName("payload_sha256");
            b.Property<int>("ProcessedRows").HasColumnType("integer").HasColumnName("processed_rows");
            b.Property<int>("RejectedRows").HasColumnType("integer").HasColumnName("rejected_rows");
            b.Property<Guid?>("ResultId").HasColumnType("uuid").HasColumnName("result_id");
            b.Property<string>("Status").IsRequired().HasMaxLength(32).HasColumnType("character varying(32)").HasColumnName("status");
            b.Property<string>("TenantId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("tenant_id");
            b.Property<DateTimeOffset?>("TombstoneUntil").HasColumnType("timestamp with time zone").HasColumnName("tombstone_until");
            b.Property<string>("TraceParent").HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("trace_parent");
            b.Property<DateTimeOffset>("UpdatedAt").HasColumnType("timestamp with time zone").HasColumnName("updated_at");
            b.Property<int>("Version").HasColumnType("integer").HasColumnName("version");
            b.HasKey("Id");
            b.HasIndex("ExpiresAt").HasDatabaseName("ix_import_operations_expires_at");
            b.HasIndex("TenantId", "IdempotencyKey").IsUnique().HasDatabaseName("ux_import_operations_tenant_idempotency_key");
            b.ToTable("import_operations", (string)null);
        });

        modelBuilder.Entity("DurableApi.Infrastructure.Persistence.Entities.ImportPayloadEntity", b =>
        {
            b.Property<Guid>("OperationId").HasColumnType("uuid").HasColumnName("operation_id");
            b.Property<byte[]>("Content").IsRequired().HasColumnType("bytea").HasColumnName("content");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone").HasColumnName("created_at");
            b.Property<string>("Sha256").IsRequired().HasMaxLength(64).HasColumnType("character(64)").IsFixedLength().HasColumnName("sha256");
            b.Property<string>("TenantId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("tenant_id");
            b.HasKey("OperationId");
            b.ToTable("import_payloads", (string)null);
        });

        modelBuilder.Entity("DurableApi.Infrastructure.Persistence.Entities.ImportRowErrorEntity", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid").HasColumnName("id");
            b.Property<string>("Code").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("code");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone").HasColumnName("created_at");
            b.Property<string>("Message").IsRequired().HasMaxLength(512).HasColumnType("character varying(512)").HasColumnName("message");
            b.Property<Guid>("OperationId").HasColumnType("uuid").HasColumnName("operation_id");
            b.Property<int>("RowNumber").HasColumnType("integer").HasColumnName("row_number");
            b.Property<string>("TenantId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("tenant_id");
            b.HasKey("Id");
            b.HasIndex("OperationId");
            b.HasIndex("TenantId", "OperationId", "RowNumber").IsUnique().HasDatabaseName("ux_import_row_errors_tenant_op_row");
            b.ToTable("import_row_errors", (string)null);
        });

        modelBuilder.Entity("DurableApi.Infrastructure.Persistence.Entities.ImportWorkItemEntity", b =>
        {
            b.Property<Guid>("OperationId").HasColumnType("uuid").HasColumnName("operation_id");
            b.Property<DateTimeOffset>("AvailableAt").HasColumnType("timestamp with time zone").HasColumnName("available_at");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone").HasColumnName("created_at");
            b.Property<DateTimeOffset?>("LeaseExpiresAt").HasColumnType("timestamp with time zone").HasColumnName("lease_expires_at");
            b.Property<long>("LeaseGeneration").HasColumnType("bigint").HasColumnName("lease_generation");
            b.Property<string>("LeaseOwner").HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("lease_owner");
            b.Property<int>("RetryCount").ValueGeneratedOnAdd().HasColumnType("integer").HasDefaultValue(0).HasColumnName("retry_count");
            b.Property<string>("State").IsRequired().HasMaxLength(32).HasColumnType("character varying(32)").HasColumnName("state");
            b.Property<string>("TenantId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("tenant_id");
            b.Property<DateTimeOffset>("UpdatedAt").HasColumnType("timestamp with time zone").HasColumnName("updated_at");
            b.HasKey("OperationId");
            b.HasIndex("State", "LeaseExpiresAt", "AvailableAt").HasDatabaseName("ix_import_work_items_claim");
            b.ToTable("import_work_items", (string)null);
        });

        modelBuilder.Entity("DurableApi.Infrastructure.Persistence.Entities.AcceptedOrderLineEntity", b =>
        {
            b.HasOne("DurableApi.Infrastructure.Persistence.Entities.ImportOperationEntity", null)
                .WithMany()
                .HasForeignKey("OperationId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });

        modelBuilder.Entity("DurableApi.Infrastructure.Persistence.Entities.ImportPayloadEntity", b =>
        {
            b.HasOne("DurableApi.Infrastructure.Persistence.Entities.ImportOperationEntity", null)
                .WithOne()
                .HasForeignKey("DurableApi.Infrastructure.Persistence.Entities.ImportPayloadEntity", "OperationId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });

        modelBuilder.Entity("DurableApi.Infrastructure.Persistence.Entities.ImportRowErrorEntity", b =>
        {
            b.HasOne("DurableApi.Infrastructure.Persistence.Entities.ImportOperationEntity", null)
                .WithMany()
                .HasForeignKey("OperationId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });

        modelBuilder.Entity("DurableApi.Infrastructure.Persistence.Entities.ImportWorkItemEntity", b =>
        {
            b.HasOne("DurableApi.Infrastructure.Persistence.Entities.ImportOperationEntity", null)
                .WithOne()
                .HasForeignKey("DurableApi.Infrastructure.Persistence.Entities.ImportWorkItemEntity", "OperationId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });
    }
}
