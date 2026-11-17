using Domain.DocumentLines;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DocumentLines;

internal sealed class DocumentLineAssetInputConfiguration : IEntityTypeConfiguration<DocumentLineAssetInput>
{
    public void Configure(EntityTypeBuilder<DocumentLineAssetInput> builder)
    {
        builder.ToTable("document_line_asset_inputs");
        builder.HasKey(input => input.Id);

        // One row per unit: the pair is what makes a captured identity addressable and forbids the
        // same slot being written twice.
        builder.HasIndex(input => new { input.DocumentLineId, input.UnitIndex }).IsUnique();

        builder.Property(input => input.AssetNumber).HasMaxLength(DocumentLineAssetInput.MaxAssetNumberLength);

        builder.Property(input => input.SerialNumber).HasMaxLength(DocumentLineAssetInput.MaxSerialNumberLength);

        builder.ToTable(tableBuilder =>
            tableBuilder.HasCheckConstraint(
                "ck_document_line_asset_inputs_unit_index_non_negative",
                "unit_index >= 0"));

        builder.HasOne<DocumentLine>().WithMany()
            .HasForeignKey(input => input.DocumentLineId)
            .OnDelete(DeleteBehavior.Restrict);

        // Denormalised so the audit registry can resolve this row straight to its WarehouseDocument
        // aggregate, matching DocumentLineAssetSelection. Without it the audit trail would record a
        // line id where a document id belongs.
        builder.HasOne<WarehouseDocument>().WithMany()
            .HasForeignKey(input => input.DocumentId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}