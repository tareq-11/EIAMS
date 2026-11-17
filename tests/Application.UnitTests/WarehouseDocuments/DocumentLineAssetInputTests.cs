using Domain.DocumentLines;
using Shouldly;
using SharedKernel;

namespace Application.UnitTests.WarehouseDocuments;

public sealed class DocumentLineAssetInputTests
{
    private static readonly Guid DocumentId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid LineId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid InputId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void Create_KeepsTheUserEnteredAssetNumber()
    {
        Result<DocumentLineAssetInput> result = DocumentLineAssetInput.Create(InputId, DocumentId, LineId, 0, "AST-2026-0001", null);

        result.IsSuccess.ShouldBeTrue();
        result.Value.AssetNumber.ShouldBe("AST-2026-0001");
        result.Value.SerialNumber.ShouldBeNull();
    }

    [Fact]
    public void Create_KeepsBothIdentitiesForASerialTrackedUnit()
    {
        Result<DocumentLineAssetInput> result = DocumentLineAssetInput.Create(InputId, DocumentId, LineId, 0, "AST-2026-0001", "SN-77");

        result.IsSuccess.ShouldBeTrue();
        result.Value.AssetNumber.ShouldBe("AST-2026-0001");
        result.Value.SerialNumber.ShouldBe("SN-77");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_TreatsABlankAssetNumberAsGenerateAtPost(string? assetNumber)
    {
        Result<DocumentLineAssetInput> result = DocumentLineAssetInput.Create(InputId, DocumentId, LineId, 0, assetNumber, null);

        result.IsSuccess.ShouldBeTrue();
        // A null asset number is a recorded decision, never a missing value: posting reads it as
        // "generate one", which is what a quantity-tracked unit like a table relies on.
        result.Value.AssetNumber.ShouldBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Create_NormalizesABlankSerialNumberToNull(string? serialNumber)
    {
        Result<DocumentLineAssetInput> result = DocumentLineAssetInput.Create(InputId, DocumentId, LineId, 1, null, serialNumber);

        result.IsSuccess.ShouldBeTrue();
        result.Value.SerialNumber.ShouldBeNull();
    }

    [Fact]
    public void Create_TrimsSurroundingWhitespaceFromBothIdentities()
    {
        Result<DocumentLineAssetInput> result = DocumentLineAssetInput.Create(
            InputId, DocumentId, LineId, 0, "  AST-2026-0001  ", "  SN-77  ");

        result.IsSuccess.ShouldBeTrue();
        result.Value.AssetNumber.ShouldBe("AST-2026-0001");
        result.Value.SerialNumber.ShouldBe("SN-77");
    }

    [Fact]
    public void Create_RecordsTheOwningDocumentAndLineSoAuditCanResolveTheAggregate()
    {
        Result<DocumentLineAssetInput> result = DocumentLineAssetInput.Create(InputId, DocumentId, LineId, 3, null, null);

        result.IsSuccess.ShouldBeTrue();
        result.Value.DocumentId.ShouldBe(DocumentId);
        result.Value.DocumentLineId.ShouldBe(LineId);
        result.Value.UnitIndex.ShouldBe(3);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    public void Create_RejectsEmptyIdentifiers(int emptyId, int emptyScope)
    {
        Guid id = emptyId == 0 ? Guid.Empty : InputId;
        Guid documentId = emptyScope == 0 ? Guid.Empty : DocumentId;
        Guid lineId = emptyScope == 1 ? Guid.Empty : LineId;

        Result<DocumentLineAssetInput> result = DocumentLineAssetInput.Create(id, documentId, lineId, 0, null, null);

        result.IsFailure.ShouldBeTrue();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-10)]
    public void Create_RejectsANegativeUnitIndex(int unitIndex)
    {
        Result<DocumentLineAssetInput> result = DocumentLineAssetInput.Create(InputId, DocumentId, LineId, unitIndex, null, null);

        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void Create_RejectsAnAssetNumberLongerThanTheAssetColumn()
    {
        string tooLong = new('A', DocumentLineAssetInput.MaxAssetNumberLength + 1);

        Result<DocumentLineAssetInput> result = DocumentLineAssetInput.Create(InputId, DocumentId, LineId, 0, tooLong, null);

        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void Create_RejectsASerialNumberLongerThanTheAssetColumn()
    {
        string tooLong = new('S', DocumentLineAssetInput.MaxSerialNumberLength + 1);

        Result<DocumentLineAssetInput> result = DocumentLineAssetInput.Create(InputId, DocumentId, LineId, 0, null, tooLong);

        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void Create_AcceptsIdentitiesExactlyAtTheColumnLimit()
    {
        string assetNumber = new('A', DocumentLineAssetInput.MaxAssetNumberLength);
        string serialNumber = new('S', DocumentLineAssetInput.MaxSerialNumberLength);

        Result<DocumentLineAssetInput> result = DocumentLineAssetInput.Create(InputId, DocumentId, LineId, 0, assetNumber, serialNumber);

        result.IsSuccess.ShouldBeTrue();
    }
}