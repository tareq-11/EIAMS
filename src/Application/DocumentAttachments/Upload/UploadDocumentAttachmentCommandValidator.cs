using FluentValidation;

namespace Application.DocumentAttachments.Upload;

internal sealed class UploadDocumentAttachmentCommandValidator : AbstractValidator<UploadDocumentAttachmentCommand>
{
    public UploadDocumentAttachmentCommandValidator()
    {
        RuleFor(c => c.DocumentId).NotEmpty();
        RuleFor(c => c.AttachmentType).IsInEnum();
        RuleFor(c => c.OriginalFilename).NotEmpty();
        RuleFor(c => c.MimeType).NotEmpty();
        // Empty content is deliberately NOT validated here: a FluentValidation failure surfaces as
        // a generic 400 VALIDATION_GENERAL envelope, which would pre-empt the handler's
        // DocumentAttachmentErrors.FileEmpty. D-ATT-01 requires empty content to answer 422 with the
        // stable code DocumentAttachments.FileEmpty, so the handler owns that check.
        RuleFor(c => c.ExpectedRowVersion).GreaterThan(0);
    }
}
