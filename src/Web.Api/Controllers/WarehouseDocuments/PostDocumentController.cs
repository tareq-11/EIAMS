using Application.Abstractions.Messaging;
using Application.WarehouseDocuments.Post;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.WarehouseDocuments;

[ApiController]
[Route("warehouse-documents")]
[Tags(Tags.WarehouseDocuments)]
public sealed class PostDocumentController(
    ICommandHandler<PostDocumentCommand, PostDocumentResponse> handler) : ControllerBase
{
    public sealed record RequestBody([property: JsonRequired] int ExpectedRowVersion);

    // This action deliberately declares only [Authorize] instead of [HasPermission(document.post)].
    // The policy gate would answer an authenticated-but-unauthorized caller with 403 before the
    // handler runs, and for the posting action specifically that 403-vs-404 difference is a scope
    // leak: a caller could probe which document ids exist and which warehouse each belongs to by
    // watching for 403 versus 404 (task §11 / D-ATT-01-era concealment). The handler therefore owns
    // the scope-aware permission check and answers WarehouseDocumentErrors.NotFound (404) for both
    // "no such document" and "not authorized to post it", so the two are indistinguishable.
    // Authentication is still mandatory. Every other document action keeps its [HasPermission] 403.
    [HttpPost("{documentId:guid}/post")]
    [Authorize]
    [ProducesResponseType<ApiResponse<PostDocumentResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    [EnableRateLimiting(RateLimitingPolicies.Posting)]
    public async Task<IResult> Handle(
        Guid documentId,
        RequestBody request,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var command = new PostDocumentCommand(documentId, request.ExpectedRowVersion, idempotencyKey);

        Result<PostDocumentResponse> result = await handler.Handle(command, cancellationToken);

        return result.ToApiResponse(HttpContext);
    }
}
