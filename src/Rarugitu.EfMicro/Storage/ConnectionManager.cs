using System.Data;
using System.Data.Common;

namespace Rarugitu.EfMicro.Storage;

/// <summary>
/// Per-context connection and transaction state (ARCHITECTURE.md §5, CTX-4, TX-1..TX-4). Implemented by
/// <see cref="ConnectionManager"/>; the update, storage and diagnostics area owns it.
/// </summary>
internal interface IConnectionManager
{
    MicroTransaction? CurrentTransaction { get; }

    /// <summary>The external ADO.NET transaction set with <c>UseTransaction</c>, if any.</summary>
    DbTransaction? ExternalTransaction { get; }

    /// <summary>Gets a connection for one operation; disposing the lease releases it.</summary>
    ValueTask<ConnectionLease> LeaseAsync(CancellationToken cancellationToken);

    ConnectionLease Lease();

    Task<MicroTransaction> BeginTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken);

    void UseTransaction(DbTransaction? transaction);
}

/// <summary>
/// Without a transaction every operation opens its own pooled connection, so concurrent operations on one context are
/// safe (CTX-4). With a transaction, or a user-supplied connection, operations share one connection and a concurrency
/// guard rejects overlapping operations (TX-3). User-supplied connections are never disposed; their state is restored.
/// </summary>
internal sealed class ConnectionManager(MicroContext context) : IConnectionManager
{
    private MicroTransaction? _transaction;
    private DbTransaction? _externalTransaction;
    private int _busy;

    public MicroTransaction? CurrentTransaction => _transaction;

    public DbTransaction? ExternalTransaction => _externalTransaction;

    public async ValueTask<ConnectionLease> LeaseAsync(CancellationToken cancellationToken)
    {
        context.CheckDisposed();
        if (ActiveTransaction() is { } transaction)
        {
            EnterGuard(inTransaction: true);
            return new ConnectionLease(this, GetConnection(transaction), transaction, LeaseKind.Shared);
        }

        var provider = context.Options.Provider!;
        if (provider.Connection is { } userConnection)
        {
            EnterGuard(inTransaction: false);
            try
            {
                var wasClosed = userConnection.State != ConnectionState.Open;
                if (wasClosed)
                {
                    await userConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
                }

                return new ConnectionLease(this, userConnection, null, wasClosed ? LeaseKind.SharedCloseOnRelease : LeaseKind.Shared);
            }
            catch
            {
                ExitGuard();
                throw;
            }
        }

        var connection = CreateConnection(provider);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new ConnectionLease(this, connection, null, LeaseKind.Owned);
    }

    public ConnectionLease Lease()
    {
        context.CheckDisposed();
        if (ActiveTransaction() is { } transaction)
        {
            EnterGuard(inTransaction: true);
            return new ConnectionLease(this, GetConnection(transaction), transaction, LeaseKind.Shared);
        }

        var provider = context.Options.Provider!;
        if (provider.Connection is { } userConnection)
        {
            EnterGuard(inTransaction: false);
            try
            {
                var wasClosed = userConnection.State != ConnectionState.Open;
                if (wasClosed)
                {
                    userConnection.Open();
                }

                return new ConnectionLease(this, userConnection, null, wasClosed ? LeaseKind.SharedCloseOnRelease : LeaseKind.Shared);
            }
            catch
            {
                ExitGuard();
                throw;
            }
        }

        var connection = CreateConnection(provider);
        try
        {
            connection.Open();
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        return new ConnectionLease(this, connection, null, LeaseKind.Owned);
    }

    public async Task<MicroTransaction> BeginTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        context.CheckDisposed();
        if (_transaction is not null || _externalTransaction is not null)
        {
            throw new InvalidOperationException(
                "EF Micro: the context already has an active transaction. Commit or dispose it before beginning another one (nested transactions are not supported).");
        }

        var provider = context.Options.Provider!;
        DbConnection connection;
        bool ownsConnection;
        var closeOnEnd = false;
        if (provider.Connection is { } userConnection)
        {
            connection = userConnection;
            ownsConnection = false;
            if (userConnection.State != ConnectionState.Open)
            {
                await userConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
                closeOnEnd = true;
            }
        }
        else
        {
            connection = CreateConnection(provider);
            ownsConnection = true;
            try
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        DbTransaction dbTransaction;
        try
        {
            dbTransaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await ReleaseTransactionConnectionAsync(connection, ownsConnection, closeOnEnd).ConfigureAwait(false);
            throw;
        }

        context.Options.Logger.TransactionStarted(isolationLevel);
        _transaction = new MicroTransaction(this, dbTransaction, connection, ownsConnection, closeOnEnd, context.Options.Logger);
        return _transaction;
    }

    public void UseTransaction(DbTransaction? transaction)
    {
        context.CheckDisposed();
        if (_transaction is not null)
        {
            throw new InvalidOperationException("EF Micro: UseTransaction cannot be called while a transaction started with BeginTransactionAsync is active.");
        }

        if (transaction is not null && transaction.Connection is null)
        {
            throw new InvalidOperationException("EF Micro: the transaction passed to UseTransaction has already completed (its Connection is null).");
        }

        _externalTransaction = transaction;
    }

    internal void OnTransactionEnded(MicroTransaction transaction)
    {
        if (ReferenceEquals(_transaction, transaction))
        {
            _transaction = null;
        }
    }

    internal static async ValueTask ReleaseTransactionConnectionAsync(DbConnection connection, bool owns, bool close)
    {
        if (owns)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        else if (close)
        {
            await connection.CloseAsync().ConfigureAwait(false);
        }
    }

    internal void ExitGuard() => Volatile.Write(ref _busy, 0);

    private DbTransaction? ActiveTransaction() => _transaction?.DbTransaction ?? _externalTransaction;

    private static DbConnection GetConnection(DbTransaction transaction)
        => transaction.Connection
           ?? throw new InvalidOperationException("EF Micro: the active transaction has already completed. Dispose it or call UseTransaction(null).");

    private static DbConnection CreateConnection(Providers.DatabaseProvider provider)
        => provider.DataSource?.CreateConnection() ?? provider.CreateConnection();

    private void EnterGuard(bool inTransaction)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            throw new InvalidOperationException(
                inTransaction
                    ? "A second operation was started on this context instance while a transaction is active. Operations in a transaction share one connection, so await each operation before starting the next one (TX-3)."
                    : "A second operation was started on this context instance while it uses a user-supplied DbConnection. Operations on one connection cannot overlap; await each operation before starting the next one.");
        }
    }
}

internal enum LeaseKind
{
    /// <summary>The connection was opened for this operation and is disposed afterwards.</summary>
    Owned,

    /// <summary>A shared (transaction or user) connection; release only exits the guard.</summary>
    Shared,

    /// <summary>A user connection opened for this operation; closed again afterwards to restore its state.</summary>
    SharedCloseOnRelease,
}

/// <summary>A connection borrowed for one operation.</summary>
internal sealed class ConnectionLease : IDisposable, IAsyncDisposable
{
    private readonly ConnectionManager _manager;
    private readonly LeaseKind _kind;
    private bool _released;

    internal ConnectionLease(ConnectionManager manager, DbConnection connection, DbTransaction? transaction, LeaseKind kind)
    {
        _manager = manager;
        Connection = connection;
        Transaction = transaction;
        _kind = kind;
    }

    public DbConnection Connection { get; }

    public DbTransaction? Transaction { get; }

    /// <summary>Whether the operation runs inside a user or explicit transaction (else multi-statement writes need their own, TX-1).</summary>
    public bool InTransaction => Transaction is not null;

    public DbCommand CreateCommand(string commandText, int? commandTimeout)
    {
        var command = Connection.CreateCommand();
        command.CommandText = commandText;
        command.Transaction = Transaction;
        if (commandTimeout is { } timeout)
        {
            command.CommandTimeout = timeout;
        }

        return command;
    }

    public void Dispose()
    {
        if (_released)
        {
            return;
        }

        _released = true;
        switch (_kind)
        {
            case LeaseKind.Owned:
                Connection.Dispose();
                break;
            case LeaseKind.SharedCloseOnRelease:
                try
                {
                    Connection.Close();
                }
                finally
                {
                    _manager.ExitGuard();
                }

                break;
            default:
                _manager.ExitGuard();
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_released)
        {
            return;
        }

        _released = true;
        switch (_kind)
        {
            case LeaseKind.Owned:
                await Connection.DisposeAsync().ConfigureAwait(false);
                break;
            case LeaseKind.SharedCloseOnRelease:
                try
                {
                    await Connection.CloseAsync().ConfigureAwait(false);
                }
                finally
                {
                    _manager.ExitGuard();
                }

                break;
            default:
                _manager.ExitGuard();
                break;
        }
    }
}
