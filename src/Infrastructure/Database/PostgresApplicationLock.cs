using Application.Abstractions.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastructure.Database;

internal sealed class PostgresApplicationLock(ApplicationDbContext dbContext) : IApplicationLock
{
    public async Task AcquireAsync(string resourceKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceKey);

        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({resourceKey}, 0))",
            cancellationToken);
    }

    public async Task<bool> TryAcquireAsync(string resourceKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceKey);

        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Application locks require an active database transaction.");
        }

        DbConnection connection = dbContext.Database.GetDbConnection();
        await using DbCommand command = connection.CreateCommand();
        command.Transaction = dbContext.Database.CurrentTransaction.GetDbTransaction();
        command.CommandText = "SELECT pg_try_advisory_xact_lock(hashtextextended(@resource_key, 0))";
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = "resource_key";
        parameter.Value = resourceKey;
        command.Parameters.Add(parameter);

        object? result = await command.ExecuteScalarAsync(cancellationToken);
        return result is true;
    }
}
