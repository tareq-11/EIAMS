using FluentValidation;

namespace Application.WarehouseDocuments.CreateReversal;

internal sealed class CreateReversalDocumentCommandValidator : AbstractValidator<CreateReversalDocumentCommand>
{
    public CreateReversalDocumentCommandValidator()
    {
        RuleFor(c => c.SourceDocumentId).NotEmpty();
        RuleFor(c => c.IdempotencyKey)
            .NotEqual(Guid.Empty)
            .When(c => c.IdempotencyKey.HasValue);
        RuleFor(c => c.Reason).NotEmpty().MaximumLength(500)
            .When(c => c.Reason is not null);
    }
}
