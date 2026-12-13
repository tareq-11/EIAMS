using Application.Abstractions.Data;
using Microsoft.EntityFrameworkCore.Storage;
using SharedKernel;

namespace Infrastructure.Database;

internal sealed class EfApplicationTransaction(ApplicationDbContext dbContext) : IApplicationTransaction
{
    private int nestedJoinDepth;

    public IDisposable JoinNestedTransactions()
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Nested transaction joining requires an active database transaction.");
        }

        nestedJoinDepth++;
        return new JoinScope(this);
    }

    public async Task<Result> ExecuteAsync(
        Func<CancellationToken, Task<Result>> action,
        CancellationToken cancellationToken)
    {
        if (nestedJoinDepth > 0)
        {
            return await action(cancellationToken);
        }

        await using IDbContextTransaction transaction =
            await dbContext.Database.BeginTransactionAsync(cancellationToken);
        bool committed = false;

        try
        {
            Result result = await action(cancellationToken);

            if (result.IsFailure)
            {
                await transaction.RollbackAsync(cancellationToken);
                return result;
            }

            await transaction.CommitAsync(cancellationToken);
            committed = true;
            await dbContext.FlushPostCommitActionsAsync(CancellationToken.None);
            return result;
        }
        finally
        {
            if (!committed)
            {
                dbContext.DiscardPostCommitActions();
            }
        }
    }

    public async Task<Result<TResult>> ExecuteAsync<TResult>(
        Func<CancellationToken, Task<Result<TResult>>> action,
        CancellationToken cancellationToken)
    {
        if (nestedJoinDepth > 0)
        {
            return await action(cancellationToken);
        }

        await using IDbContextTransaction transaction =
            await dbContext.Database.BeginTransactionAsync(cancellationToken);
        bool committed = false;

        try
        {
            Result<TResult> result = await action(cancellationToken);

            if (result.IsFailure)
            {
                await transaction.RollbackAsync(cancellationToken);
                return result;
            }

            await transaction.CommitAsync(cancellationToken);
            committed = true;
            await dbContext.FlushPostCommitActionsAsync(CancellationToken.None);
            return result;
        }
        finally
        {
            if (!committed)
            {
                dbContext.DiscardPostCommitActions();
            }
        }
    }

    private sealed class JoinScope(EfApplicationTransaction owner) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            owner.nestedJoinDepth--;
        }
    }
}
