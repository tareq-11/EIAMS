using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Common;
using Domain.MaterialCategories;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.MaterialCategories.Move;

internal sealed class MoveMaterialCategoryCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService scopeAuthorizationService)
    : ICommandHandler<MoveMaterialCategoryCommand>
{
    public async Task<Result> Handle(MoveMaterialCategoryCommand command, CancellationToken cancellationToken)
    {
        bool authorized = await scopeAuthorizationService.HasPermissionInScopeAsync(
            userContext.UserId,
            PermissionCodes.MaterialCategories.Manage,
            ScopeType.Enterprise,
            scopeId: null,
            cancellationToken);

        if (!authorized)
        {
            return Result.Failure(MaterialCategoryErrors.Forbidden);
        }

        MaterialCategory? category = await context.MaterialCategories
            .SingleOrDefaultAsync(candidate => candidate.Id == command.MaterialCategoryId, cancellationToken);

        if (category is null)
        {
            return Result.Failure(MaterialCategoryErrors.NotFound(command.MaterialCategoryId));
        }

        if (command.ParentCategoryId is Guid parentCategoryId)
        {
            MaterialCategory? parent = await context.MaterialCategories
                .SingleOrDefaultAsync(candidate => candidate.Id == parentCategoryId, cancellationToken);

            if (parent is null)
            {
                return Result.Failure(MaterialCategoryErrors.ParentNotFound(parentCategoryId));
            }

            if (parent.MaterialDomainId != category.MaterialDomainId)
            {
                return Result.Failure(MaterialCategoryErrors.ParentInDifferentDomain(parentCategoryId));
            }

            if (await WouldCreateCycleAsync(category.Id, parent, cancellationToken))
            {
                return Result.Failure(MaterialCategoryErrors.CircularParent);
            }
        }

        category.MoveTo(command.ParentCategoryId);

        await context.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }

    private async Task<bool> WouldCreateCycleAsync(
        Guid categoryId,
        MaterialCategory candidateParent,
        CancellationToken cancellationToken)
    {
        // One batched read of the id -> parent map, then walk it in memory. This replaces the
        // previous per-ancestor SingleOrDefaultAsync loop (N+1 in the depth of the tree) while
        // preserving its exact semantics, including a missing ancestor row ending the walk.
        // Trade-off: whole-table 2-column AsNoTracking read vs per-node lookups (fine at catalog sizes; revisit if categories grow large).
        Dictionary<Guid, Guid?> parentById = await context.MaterialCategories
            .AsNoTracking()
            .Select(category => new { category.Id, category.ParentCategoryId })
            .ToDictionaryAsync(category => category.Id, category => category.ParentCategoryId, cancellationToken);

        Guid? currentId = candidateParent.Id;
        HashSet<Guid> visited = [];

        while (currentId is Guid current)
        {
            if (current == categoryId || !visited.Add(current))
            {
                return true;
            }

            if (!parentById.TryGetValue(current, out Guid? parentId))
            {
                return false;
            }

            currentId = parentId;
        }

        return false;
    }
}
