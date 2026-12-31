using DurableApi.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DurableApi.Infrastructure.Persistence;

public sealed class ImportDbContext : DbContext
{
    public ImportDbContext(DbContextOptions<ImportDbContext> options)
        : base(options)
    {
    }

    internal DbSet<ImportOperationEntity> ImportOperations => Set<ImportOperationEntity>();
    internal DbSet<ImportPayloadEntity> ImportPayloads => Set<ImportPayloadEntity>();
    internal DbSet<ImportWorkItemEntity> ImportWorkItems => Set<ImportWorkItemEntity>();
    internal DbSet<AcceptedOrderLineEntity> AcceptedOrderLines => Set<AcceptedOrderLineEntity>();
    internal DbSet<ImportRowErrorEntity> ImportRowErrors => Set<ImportRowErrorEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ConfigureImportOperation(modelBuilder);
        ConfigureImportPayload(modelBuilder);
        ConfigureImportWorkItem(modelBuilder);
        ConfigureAcceptedOrderLine(modelBuilder);
        ConfigureImportRowError(modelBuilder);
    }

    private static void ConfigureImportOperation(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ImportOperationEntity>(entity =>
        {
            entity.ToTable("import_operations");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.TenantId).HasColumnName("tenant_id").HasMaxLength(128).IsRequired();
            entity.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128).IsRequired();
            entity.Property(x => x.PayloadSha256).HasColumnName("payload_sha256").HasMaxLength(64).IsFixedLength().IsRequired();
            entity.Property(x => x.OriginalFileName).HasColumnName("original_file_name").HasMaxLength(256).IsRequired();
            entity.Property(x => x.ByteLength).HasColumnName("byte_length").IsRequired();
            entity.Property(x => x.DeclaredRowCount).HasColumnName("declared_row_count").IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
            entity.Property(x => x.Version).HasColumnName("version").IsRequired();
            entity.Property(x => x.ProcessedRows).HasColumnName("processed_rows").IsRequired();
            entity.Property(x => x.AcceptedRows).HasColumnName("accepted_rows").IsRequired();
            entity.Property(x => x.RejectedRows).HasColumnName("rejected_rows").IsRequired();
            entity.Property(x => x.ResultId).HasColumnName("result_id");
            entity.Property(x => x.ErrorCode).HasColumnName("error_code").HasMaxLength(64);
            entity.Property(x => x.TraceParent).HasColumnName("trace_parent").HasMaxLength(128);
            entity.Property(x => x.ChecksumAlgorithm).HasColumnName("checksum_algorithm").HasMaxLength(16).HasDefaultValue("sha256").IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(x => x.CompletedAt).HasColumnName("completed_at");
            entity.Property(x => x.ExpiresAt).HasColumnName("expires_at");
            entity.Property(x => x.TombstoneUntil).HasColumnName("tombstone_until");

            entity.HasIndex(x => new { x.TenantId, x.IdempotencyKey })
                .IsUnique()
                .HasDatabaseName("ux_import_operations_tenant_idempotency_key");

            entity.HasIndex(x => x.ExpiresAt)
                .HasDatabaseName("ix_import_operations_expires_at");
        });
    }

    private static void ConfigureImportPayload(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ImportPayloadEntity>(entity =>
        {
            entity.ToTable("import_payloads");
            entity.HasKey(x => x.OperationId);
            entity.Property(x => x.OperationId).HasColumnName("operation_id");
            entity.Property(x => x.TenantId).HasColumnName("tenant_id").HasMaxLength(128).IsRequired();
            entity.Property(x => x.Content).HasColumnName("content").IsRequired();
            entity.Property(x => x.Sha256).HasColumnName("sha256").HasMaxLength(64).IsFixedLength().IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();

            entity.HasOne<ImportOperationEntity>()
                .WithOne()
                .HasForeignKey<ImportPayloadEntity>(x => x.OperationId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureImportWorkItem(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ImportWorkItemEntity>(entity =>
        {
            entity.ToTable("import_work_items");
            entity.HasKey(x => x.OperationId);
            entity.Property(x => x.OperationId).HasColumnName("operation_id");
            entity.Property(x => x.TenantId).HasColumnName("tenant_id").HasMaxLength(128).IsRequired();
            entity.Property(x => x.State).HasColumnName("state").HasMaxLength(32).IsRequired();
            entity.Property(x => x.LeaseOwner).HasColumnName("lease_owner").HasMaxLength(128);
            entity.Property(x => x.LeaseExpiresAt).HasColumnName("lease_expires_at");
            entity.Property(x => x.LeaseGeneration).HasColumnName("lease_generation").IsRequired();
            entity.Property(x => x.RetryCount).HasColumnName("retry_count").HasDefaultValue(0).IsRequired();
            entity.Property(x => x.AvailableAt).HasColumnName("available_at").IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();

            entity.HasIndex(x => new { x.State, x.LeaseExpiresAt, x.AvailableAt })
                .HasDatabaseName("ix_import_work_items_claim");

            entity.HasOne<ImportOperationEntity>()
                .WithOne()
                .HasForeignKey<ImportWorkItemEntity>(x => x.OperationId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureAcceptedOrderLine(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AcceptedOrderLineEntity>(entity =>
        {
            entity.ToTable("accepted_order_lines");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.TenantId).HasColumnName("tenant_id").HasMaxLength(128).IsRequired();
            entity.Property(x => x.OperationId).HasColumnName("operation_id").IsRequired();
            entity.Property(x => x.RowNumber).HasColumnName("row_number").IsRequired();
            entity.Property(x => x.Sku).HasColumnName("sku").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Quantity).HasColumnName("quantity").IsRequired();
            entity.Property(x => x.UnitPrice).HasPrecision(18, 4).HasColumnName("unit_price").IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();

            entity.HasIndex(x => new { x.TenantId, x.OperationId, x.RowNumber })
                .IsUnique()
                .HasDatabaseName("ux_accepted_order_lines_tenant_op_row");

            entity.HasOne<ImportOperationEntity>()
                .WithMany()
                .HasForeignKey(x => x.OperationId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureImportRowError(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ImportRowErrorEntity>(entity =>
        {
            entity.ToTable("import_row_errors");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.TenantId).HasColumnName("tenant_id").HasMaxLength(128).IsRequired();
            entity.Property(x => x.OperationId).HasColumnName("operation_id").IsRequired();
            entity.Property(x => x.RowNumber).HasColumnName("row_number").IsRequired();
            entity.Property(x => x.Code).HasColumnName("code").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Message).HasColumnName("message").HasMaxLength(512).IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();

            entity.HasIndex(x => new { x.TenantId, x.OperationId, x.RowNumber })
                .IsUnique()
                .HasDatabaseName("ux_import_row_errors_tenant_op_row");

            entity.HasOne<ImportOperationEntity>()
                .WithMany()
                .HasForeignKey(x => x.OperationId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
