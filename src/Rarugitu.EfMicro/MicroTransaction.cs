using System.Data.Common;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro;

/// <summary>
/// A transaction started with <see cref="MicroContext.BeginTransactionAsync"/> (TX-2). Every operation on the context
/// uses it until it is committed or rolled back. Disposing without committing rolls back.
/// </summary>
public sealed class MicroTransaction : IAsyncDisposable, IDisposable
{
    private readonly ConnectionManager _manager;
    private readonly DbConnection _connection;
    private readonly bool _ownsConnection;
    private readonly bool _closeConnection;
    private readonly MicroLogger _logger;
    private bool _completed;
    private bool _commitFailed;
    private bool _disposed;

    internal MicroTransaction(ConnectionManager manager, DbTransaction transaction, DbConnection connection, bool ownsConnection, bool closeConnection, MicroLogger logger)
    {
        _manager = manager;
        DbTransaction = transaction;
        _connection = connection;
        _ownsConnection = ownsConnection;
        _closeConnection = closeConnection;
        _logger = logger;
    }

    /// <summary>The underlying ADO.NET transaction, for sharing with Dapper or raw ADO.NET (TX-4).</summary>
    public DbTransaction DbTransaction { get; }

    /// <summary>
    /// Commits the transaction. When the commit fails, the transaction is rolled back and ends, so the context can be
    /// used again; a later <see cref="RollbackAsync"/> or dispose does nothing. On PostgreSQL a transaction in which a
    /// command failed cannot be committed: this throws <see cref="InvalidOperationException"/> instead of reporting the
    /// database's silent rollback as success.
    /// </summary>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        EnsureActive();
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await _manager.Provider.CommitTransactionAsync(DbTransaction, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The transaction cannot go on: the database rolled it back, or the outcome is unknown. End it (disposing
            // the DbTransaction rolls back whatever is left) so the context is not left holding a dead transaction.
            _completed = true;
            _commitFailed = true;
            _logger.TransactionRolledBack();
            await EndAfterFailureAsync().ConfigureAwait(false);
            throw;
        }

        _completed = true;
        _logger.TransactionCommitted();
        await EndAsync().ConfigureAwait(false);
    }

    /// <summary>Rolls back the transaction. After a failed <see cref="CommitAsync"/> it was already rolled back, and this does nothing.</summary>
    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (_commitFailed)
        {
            return;
        }

        EnsureActive();
        await DbTransaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        _completed = true;
        _logger.TransactionRolledBack();
        await EndAsync().ConfigureAwait(false);
    }

    /// <summary>Creates a savepoint to roll back to later (TX-6). Supported by SQL Server and PostgreSQL.</summary>
    public async Task CreateSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureSavepointsUsable(name);
        await DbTransaction.SaveAsync(name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Rolls back everything done after the savepoint; the transaction stays active (TX-6).</summary>
    public async Task RollbackToSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureSavepointsUsable(name);
        await DbTransaction.RollbackAsync(name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Releases (forgets) a savepoint (TX-6). A no-op on SQL Server, which has no release statement.</summary>
    public async Task ReleaseSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureSavepointsUsable(name);
        await DbTransaction.ReleaseAsync(name, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (!_completed)
        {
            _completed = true;
            _logger.TransactionRolledBack();
        }

        await EndAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_completed)
        {
            _completed = true;
            _logger.TransactionRolledBack();
        }

        _manager.OnTransactionEnded(this);
        DbTransaction.Dispose();
        if (_ownsConnection)
        {
            _connection.Dispose();
        }
        else if (_closeConnection)
        {
            _connection.Close();
        }
    }

    private async ValueTask EndAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _manager.OnTransactionEnded(this);
        await DbTransaction.DisposeAsync().ConfigureAwait(false);
        await ConnectionManager.ReleaseTransactionConnectionAsync(_connection, _ownsConnection, _closeConnection).ConfigureAwait(false);
    }

    private async ValueTask EndAfterFailureAsync()
    {
        try
        {
            await EndAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is DbException or InvalidOperationException)
        {
            // The connection may be broken; the original error matters more.
        }
    }

    private void EnsureSavepointsUsable(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        EnsureActive();
    }

    private void EnsureActive()
    {
        if (_commitFailed)
        {
            throw new InvalidOperationException("EF Micro: the transaction failed to commit and was rolled back.");
        }

        if (_completed || _disposed)
        {
            throw new InvalidOperationException("EF Micro: the transaction has already been committed or rolled back.");
        }
    }
}
