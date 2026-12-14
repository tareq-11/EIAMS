using Application.UnitTests.Abstractions;
using Application.WarehouseDocuments.Opening;
using Domain.Common;
using Domain.DocumentLines;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;
using Shouldly;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// BE-FIX-J Item 1: submission must mirror the posting disposition check
/// (<see cref="OpeningPostingStrategyTests"/>). ANY existing
/// <see cref="WarehouseInitializationState"/> row - Initialized (real or zero-stock) or
/// Reversed - rejects at submission with WarehouseAlreadyInitialized, instead of letting a
/// Reversed warehouse submit and only fail at posting.
/// </summary>
public sealed class OpeningSubmissionValidatorTests : BaseHandlerTest
{
    private static readonly DateTime PostedAtUtc = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("Initialized")]
    [InlineData("ZeroStock")]
    [InlineData("Reversed")]
    public async Task ValidateAsync_Should_RejectOpening_WhenInitializationStateRowExists(string disposition)
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, DocumentLine line) = CreateOpening();

        WarehouseInitializationState state = disposition switch
        {
            "ZeroStock" => WarehouseInitializationState.RecordZeroStock(
                document.WarehouseId, new DateOnly(2026, 1, 1), PostedAtUtc, Guid.NewGuid()),
            "Reversed" => ReversedState(document.WarehouseId, document.Id),
            _ => WarehouseInitializationState.RecordInitial(
                document.WarehouseId, document.Id, new DateOnly(2026, 1, 1), isZeroStock: false, PostedAtUtc, Guid.NewGuid())
        };
        context.WarehouseInitializationStates.Add(state);
        await context.SaveChangesAsync();

        Result result = await new OpeningSubmissionValidator(context).ValidateAsync(
            document, [line], CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("OpeningDocuments.WarehouseAlreadyInitialized");
        // The pre-existing row is untouched: no second state row was written.
        (await context.WarehouseInitializationStates.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task ValidateAsync_Should_Pass_WhenNoInitializationStateExists()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, DocumentLine line) = CreateOpening();

        Result result = await new OpeningSubmissionValidator(context).ValidateAsync(
            document, [line], CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    private static WarehouseInitializationState ReversedState(Guid warehouseId, Guid sourceDocumentId)
    {
        var state = WarehouseInitializationState.RecordInitial(
            warehouseId,
            sourceDocumentId,
            new DateOnly(2026, 1, 1),
            isZeroStock: false,
            PostedAtUtc,
            Guid.NewGuid());
        state.MarkReversed(PostedAtUtc.AddDays(1), Guid.NewGuid()).IsSuccess.ShouldBeTrue();
        return state;
    }

    private static (WarehouseDocument Document, DocumentLine Line) CreateOpening()
    {
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            Guid.NewGuid(),
            DocumentType.Opening,
            $"OPN-{Guid.NewGuid():N}");
        document.SetOpeningAsOfDate(new DateOnly(2026, 1, 1)).IsSuccess.ShouldBeTrue();

        DocumentLine line = DocumentLine.Create(
            Guid.NewGuid(),
            document.Id,
            Guid.NewGuid(),
            DocumentLineType.Normal,
            5m,
            Guid.NewGuid(),
            5m,
            null,
            null,
            null,
            OpeningType.Initial).Value;

        return (document, line);
    }
}
