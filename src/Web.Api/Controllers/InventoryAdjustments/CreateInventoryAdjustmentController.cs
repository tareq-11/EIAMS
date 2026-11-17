using Application.Abstractions.Authorization;
using Application.Abstractions.Messaging;
using Application.InventoryAdjustments;
using Application.InventoryAdjustments.Create;
using Application.InventoryAdjustments.CreateDisposal;
using Application.InventoryAdjustments.GetById;
using Domain.Common;
using Domain.InventoryAdjustments;
using Microsoft.AspNetCore.Mvc;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Controllers.InventoryAdjustments;

public sealed record CreateAdjustmentRequest(
    [property: JsonRequired] Guid WarehouseId,
    [property: JsonRequired] AdjustmentKind Purpose,
    [property: JsonRequired] string Reason,
    Guid? CountId,
    [property: JsonRequired] IReadOnlyList<AdjustmentDraftLineRequest> Lines,
    [property: JsonRequired] int RowVersion);

[ApiController]
[Route("adjustments")]
[Tags(Tags.WarehouseDocuments)]
public sealed class CreateInventoryAdjustmentController(
    ICommandHandler<CreateInventoryAdjustmentCommand, Guid> createHandler,
    ICommandHandler<CreateDisposalCommand, Guid> disposalHandler,
    IQueryHandler<GetInventoryAdjustmentByIdQuery, InventoryAdjustmentDetailsResponse> detailHandler) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType<ApiResponse<InventoryAdjustmentDetailsResponse>>(StatusCodes.Status201Created)]
    [HasPermission(PermissionCodes.WarehouseDocuments.Create)]
    public async Task<IResult> Handle(CreateAdjustmentRequest request, CancellationToken cancellationToken)
    {
        Result<Guid>? createResult = request.Purpose switch
        {
            AdjustmentKind.CountVariance or AdjustmentKind.DirectCorrection =>
                await createHandler.Handle(ToCreateCommand(request), cancellationToken),
            AdjustmentKind.Disposal => await HandleDisposalAsync(request, cancellationToken),
            _ => Result.Failure<Guid>(InventoryAdjustmentErrors.KindInvalid),
        };

        if (createResult.IsFailure)
        {
            return createResult.ToApiResponse(HttpContext);
        }

        Result<InventoryAdjustmentDetailsResponse> detail = await detailHandler.Handle(
            new GetInventoryAdjustmentByIdQuery(createResult.Value), cancellationToken);
        return detail.ToCreatedApiResponse(
            HttpContext,
            adjustment => $"/api/v1/adjustments/{createResult.Value}");
    }

    private static CreateInventoryAdjustmentCommand ToCreateCommand(CreateAdjustmentRequest request) => new(
        request.WarehouseId,
        request.Purpose,
        request.CountId,
        request.Reason,
        request.Lines.Select(line => new AdjustmentDraftLine(
            line.MaterialId, line.QuantityDelta, line.Reason, line.AssetId, line.AdjustmentLineId)).ToList());

    private async Task<Result<Guid>> HandleDisposalAsync(
        CreateAdjustmentRequest request,
        CancellationToken cancellationToken)
    {
        // The disposal purpose is served entirely by the disposal command; the line payload
        // only carries the asset reference per line.
        if (request.CountId.HasValue)
        {
            return Result.Failure<Guid>(InventoryAdjustmentErrors.CountIdForbidden);
        }

        if (request.Lines.Any(line => line.AssetId is null || line.AssetId == Guid.Empty))
        {
            return Result.Failure<Guid>(new ValidationError(
            [
                Error.Problem("Lines", "A disposal line must reference the asset it disposes.")
            ]));
        }

        CreateDisposalCommand command = new(
            request.WarehouseId,
            request.Lines.Select(line => line.AssetId!.Value).ToList(),
            request.Reason);
        return await disposalHandler.Handle(command, cancellationToken);
    }
}
