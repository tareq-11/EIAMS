using Domain.Common;
using Domain.WarehouseDocuments;
using FluentValidation;

namespace Application.WarehouseDocuments.Create;

internal sealed class CreateWarehouseDocumentCommandValidator : AbstractValidator<CreateWarehouseDocumentCommand>
{
    public CreateWarehouseDocumentCommandValidator()
    {
        RuleFor(c => c.WarehouseId).NotEmpty();
        RuleFor(c => c.DocumentType).IsInEnum();
        RuleFor(c => c.IdempotencyKey).Must(key => !key.HasValue || key.Value != Guid.Empty);
        // An Opening created by this bare route carries no lines, so it could never
        // establish a balance; every legitimate Opening is created through the
        // complete-draft endpoint, which requires its opening as-of date. Rejecting the
        // type here answers a 400 domain error instead of the raw
        // ck_warehouse_documents_opening_as_of_date_required CHECK constraint as a 500.
        RuleFor(c => c.DocumentType)
            .Must(documentType => documentType != DocumentType.Opening)
            .WithErrorCode(WarehouseDocumentErrors.BareCreateUnsupportedType(DocumentType.Opening).Code)
            .WithMessage(WarehouseDocumentErrors.BareCreateUnsupportedType(DocumentType.Opening).Description);
    }
}
