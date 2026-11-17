using Application.WarehouseDocuments.Create;
using Domain.Common;
using Domain.WarehouseDocuments;
using FluentValidation.TestHelper;

namespace Application.UnitTests.M4;

/// <summary>
/// The bare create route (<c>POST /warehouse-documents</c>) cannot produce an
/// <see cref="DocumentType.Opening"/>: an Opening created here carries no lines, so
/// it could never establish a balance. Every legitimate Opening is created through
/// the complete-draft endpoint, which requires the opening as-of date. This rule
/// makes the request fail as a 400 domain error instead of the raw
/// <c>ck_warehouse_documents_opening_as_of_date_required</c> CHECK constraint as a 500.
/// </summary>
public sealed class CreateWarehouseDocumentValidatorOpeningTests
{
    private static readonly Guid WarehouseId = Guid.NewGuid();

    private readonly CreateWarehouseDocumentCommandValidator validator = new();

    [Fact]
    public void Validator_Should_RejectOpening_WithBareCreateUnsupportedTypeCode()
    {
        var command = new CreateWarehouseDocumentCommand(WarehouseId, DocumentType.Opening);

        TestValidationResult<CreateWarehouseDocumentCommand> result = validator.TestValidate(command);

        result.ShouldHaveValidationErrorFor(item => item.DocumentType)
            .WithErrorCode(WarehouseDocumentErrors.BareCreateUnsupportedType(DocumentType.Opening).Code);
        result.Errors
            .Single(error => error.PropertyName == nameof(CreateWarehouseDocumentCommand.DocumentType))
            .ErrorMessage.ShouldBe(
                WarehouseDocumentErrors.BareCreateUnsupportedType(DocumentType.Opening).Description);
    }

    [Theory]
    [InlineData(DocumentType.Receiving)]
    [InlineData(DocumentType.Issue)]
    [InlineData(DocumentType.Transfer)]
    [InlineData(DocumentType.Adjustment)]
    [InlineData(DocumentType.Return)]
    public void Validator_Should_StillAcceptEveryOtherDocumentType(DocumentType documentType)
    {
        var command = new CreateWarehouseDocumentCommand(WarehouseId, documentType);

        TestValidationResult<CreateWarehouseDocumentCommand> result = validator.TestValidate(command);

        result.ShouldNotHaveAnyValidationErrors();
    }
}
