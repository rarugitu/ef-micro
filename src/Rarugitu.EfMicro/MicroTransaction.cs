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

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        EnsureActive();
        await DbTransaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        _completed = true;
        _logger.TransactionCommitted();
        await EndAsync().ConfigureAwait(false);
    }

    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        EnsureActive();
        await DbTransaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        _completed = true;
        _logger.TransactionRolledBack();
        await EndAsync().ConfigureAwait(false);
    }

    /// <summary>Whether the provider supports savepoints (TX-6). Both SQL Server and PostgreSQL do.</summary>
    public bool SupportsSavepoints => DbTransaction.SupportsSavepoints;

    /// <summary>Creates a savepoint to roll back to later (TX-6).</summary>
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

    private void EnsureSavepointsUsable(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        EnsureActive();
        if (!SupportsSavepoints)
        {
            throw new NotSupportedException("EF Micro: the database provider does not support savepoints.");
        }
    }

    private void EnsureActive()
    {
        if (_completed || _disposed)
        {
            throw new InvalidOperationException("EF Micro: the transaction has already been committed or rolled back.");
        }
    }
}
