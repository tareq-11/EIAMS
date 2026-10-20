using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.InventoryAdjustments;
using Application.InventoryAdjustments.GetById;
using Application.InventoryAdjustments.UpdateDraft;
using Domain.Common;
using Domain.InventoryAdjustments;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.InventoryAdjustments;

public sealed record UpdateAdjustmentRequestBody(
    [property: JsonRequired] int RowVersion,
    string? Reason,
    [property: JsonRequired] IReadOnlyList<AdjustmentDraftLineRequest> Lines);

[ApiController]
[Route("adjustments")]
[Tags(Tags.WarehouseDocuments)]
public sealed class UpdateAdjustmentDraftController(
    ICommandHandler<UpdateAdjustmentDraftCommand, Guid> handler,
    IQueryHandler<GetInventoryAdjustmentByIdQuery, InventoryAdjustmentDetailsResponse> detailHandler) : ControllerBase
{
    [HttpPut("{id:guid}")]
    [ProducesResponseType<ApiResponse<InventoryAdjustmentDetailsResponse>>(StatusCodes.Status200OK)]
    [HasPermission(PermissionCodes.WarehouseDocuments.Edit)]
    public async Task<IResult> Handle(
        Guid id,
        UpdateAdjustmentRequestBody request,
        CancellationToken cancellationToken)
    {
        UpdateAdjustmentDraftCommand command = new(
            id,
            request.RowVersion,
            request.Reason,
            request.Lines.Select(line => new AdjustmentDraftLine(
                line.MaterialId, line.QuantityDelta, line.Reason, line.AssetId, line.AdjustmentLineId)).ToList());

        Result<Guid> result = await handler.Handle(command, cancellationToken);
        if (result.IsFailure)
        {
            return result.ToApiResponse(HttpContext);
        }

        Result<InventoryAdjustmentDetailsResponse> detail = await detailHandler.Handle(
            new GetInventoryAdjustmentByIdQuery(id), cancellationToken);
        return detail.ToApiResponse(HttpContext);
    }
}
