using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.WarehouseDocuments.CreateReversal;
using Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.InventoryAdjustments;

public sealed record ReverseAdjustmentRequestBody(
    [property: JsonRequired] string Reason,
    [property: JsonRequired] int RowVersion);

[ApiController]
[Route("adjustments")]
[Tags(Tags.WarehouseDocuments)]
public sealed class ReverseInventoryAdjustmentController(
    ICommandHandler<CreateReversalDocumentCommand, Guid> handler) : ControllerBase
{
    [HttpPost("{id:guid}/reverse")]
    [HasPermission(PermissionCodes.WarehouseDocuments.Reverse)]
    [ProducesResponseType<ApiResponse<ResourceIdResponse>>(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    [EnableRateLimiting(RateLimitingPolicies.Posting)]
    public async Task<IResult> Handle(
        Guid id,
        ReverseAdjustmentRequestBody request,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var command = new CreateReversalDocumentCommand(
            id,
            idempotencyKey,
            DocumentType.Adjustment,
            request.Reason,
            request.RowVersion);

        Result<Guid> result = await handler.Handle(command, cancellationToken);
        return result.ToCreatedApiResponse(
            HttpContext,
            reversalId => $"/api/v1/warehouse-documents/{reversalId}");
    }
}
