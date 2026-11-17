using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.WarehouseDocuments;

internal sealed class WarehouseInitializationStateConfiguration
    : IEntityTypeConfiguration<WarehouseInitializationState>
{
    public void Configure(EntityTypeBuilder<WarehouseInitializationState> builder)
    {
        builder.HasKey(s => s.Id);

        // One row per warehouse. A second Initial Opening posting for the same warehouse
        // hits this unique constraint and rolls back; concurrent posts for the same
        // warehouse serialize on the partial unique index ix_stock_movements_initial_opening_once
        // and on the row insert below.
        builder.HasIndex(s => s.WarehouseId).IsUnique();

        builder.Property(s => s.SourceDocumentId);
        builder.Property(s => s.AsOfDate);

        builder.Property(s => s.IsZeroStock);
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);

        builder.Property(s => s.InitializedAtUtc);
        builder.Property(s => s.InitializedBy);
        builder.Property(s => s.ReversedAtUtc);
        builder.Property(s => s.ReversedBy);

        builder.Property(s => s.RowVersion).IsConcurrencyToken();

        builder.ToTable(tableBuilder => tableBuilder.HasCheckConstraint(
            "ck_warehouse_initialization_state_status_valid",
            "status IN ('Initialized', 'Reversed')"));

        builder.HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(s => s.WarehouseId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}