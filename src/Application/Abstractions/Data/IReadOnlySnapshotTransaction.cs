namespace Application.Abstractions.Data;

/// <summary>Executes a bounded read operation against one repeatable-read, read-only database snapshot.</summary>
public interface IReadOnlySnapshotTransaction
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken);
}
