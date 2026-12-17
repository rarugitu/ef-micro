using System.Data.Common;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro;

/// <summary>
/// A transaction started with <see cref="MicroContext.BeginTransactionAsync(CancellationToken)"/> (TX-2), or the wrapper of an external
/// ADO.NET transaction passed to <see cref="MicroContext.UseTransaction"/> (TX-4). Every operation on the context uses it
/// until it is committed or rolled back. Disposing a transaction the context started without committing rolls back;
/// disposing the wrapper of an external transaction only stops the context from using it (its owner commits, rolls back
/// and disposes it).
/// </summary>
/// <remarks>
/// Like the context's operations, commit, rollback and savepoint calls must not overlap an operation running in the
/// transaction (TX-3). Disposing the transaction (or its context) while an operation still runs in it throws
/// <see cref="InvalidOperationException"/> without touching the busy connection; the transaction is then rolled back,
/// and its connection released, as soon as that operation ends.
/// </remarks>
public sealed class MicroTransaction : IAsyncDisposable, IDisposable
{
    private const string DisposedWhileBusy =
        "EF Micro: the transaction was disposed (directly or by disposing its context) while an operation was still running in it, or a query in it was still being enumerated. "
        + "It is rolled back, and its connection released, when that operation ends or the query's enumerator is disposed. "
        + "Await every operation and dispose every query enumerator before disposing the transaction or the context (TX-3).";

    private readonly ConnectionManager _manager;
    private readonly DbConnection _connection;
    private readonly bool _ownsConnection;
    private readonly bool _closeConnection;
    private readonly MicroLogger _logger;
    private readonly bool _external;
    private readonly DbTransaction _transaction;
    private volatile bool _mayBeAborted;
    private bool _completed;
    private bool _commitFailed;
    private bool _disposeRequested;
    private int _ended;

    /// <summary>
    /// A transaction the context started. <paramref name="mayBeAborted"/>: other code can use its connection from the
    /// start (a user-supplied connection, command interceptors), so committing must check that it was not aborted.
    /// </summary>
    internal MicroTransaction(ConnectionManager manager, DbTransaction transaction, DbConnection connection, bool ownsConnection, bool closeConnection, MicroLogger logger, bool mayBeAborted)
        : this(manager, transaction, connection, ownsConnection, closeConnection, logger, external: false, mayBeAborted)
    {
    }

    private MicroTransaction(ConnectionManager manager, DbTransaction transaction, DbConnection connection, bool ownsConnection, bool closeConnection, MicroLogger logger, bool external, bool mayBeAborted)
    {
        _manager = manager;
        _transaction = transaction;
        _connection = connection;
        _ownsConnection = ownsConnection;
        _closeConnection = closeConnection;
        _logger = logger;
        _external = external;
        _mayBeAborted = mayBeAborted;
    }

    /// <summary>The underlying ADO.NET transaction, for sharing with Dapper or raw ADO.NET (TX-4).</summary>
    /// <remarks>
    /// Commands run through it are not EF Micro's, so once it was read EF Micro cannot know whether one failed. On
    /// PostgreSQL, where a failed command aborts the whole transaction, <see cref="CommitAsync"/> then checks the
    /// transaction first (one more round trip) and throws instead of reporting the database's silent rollback as a commit.
    /// </remarks>
    public DbTransaction DbTransaction
    {
        get
        {
            _mayBeAborted = true;
            return _transaction;
        }
    }

    /// <summary>The ADO.NET transaction, for EF Micro's own commands (reading it does not mark the transaction).</summary>
    internal DbTransaction Inner => _transaction;

    /// <summary>
    /// Records that a command in the transaction may have failed without a savepoint undoing it, or that other code may
    /// have used the transaction: committing then checks first where the database can silently roll back (PostgreSQL, W-2).
    /// </summary>
    internal void MarkMayBeAborted() => _mayBeAborted = true;

    /// <summary>Whether this wraps a transaction passed to <c>UseTransaction</c>, which the context does not own.</summary>
    internal bool IsExternal => _external;

    /// <summary>Wraps a caller's transaction passed to <c>UseTransaction</c> (TX-4): never disposed by EF Micro.</summary>
    internal static MicroTransaction ForExternal(ConnectionManager manager, DbTransaction transaction, MicroLogger logger)
        => new(manager, transaction, transaction.Connection!, ownsConnection: false, closeConnection: false, logger, external: true, mayBeAborted: true);

    /// <summary>The context stops using this external transaction (<c>UseTransaction(null)</c>, another transaction, or dispose).</summary>
    internal void Detach()
    {
        _disposeRequested = true;
        if (Interlocked.Exchange(ref _ended, 1) == 0)
        {
            _manager.OnTransactionEnded(this);
        }
    }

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
        _manager.EnterTransactionGuard();
        try
        {
            try
            {
                await _manager.Provider.CommitTransactionAsync(_transaction, _mayBeAborted, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // The transaction cannot go on: the database rolled it back, or the outcome is unknown. End it (disposing
                // the DbTransaction rolls back whatever is left) so the context is not left holding a dead transaction.
                _completed = true;
                _commitFailed = true;
                _logger.TransactionRolledBack();
                if (_external)
                {
                    // Not ours to dispose: complete it with a rollback, as a successful commit would have completed it.
                    await RollbackQuietlyAsync().ConfigureAwait(false);
                }

                await EndQuietlyAsync().ConfigureAwait(false);
                throw;
            }

            _completed = true;
            _logger.TransactionCommitted();
            await EndAsync().ConfigureAwait(false);
        }
        finally
        {
            await _manager.ExitGuardAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Rolls back the transaction; it ends even when the rollback fails (e.g. a broken connection). After a failed
    /// <see cref="CommitAsync"/> it was already rolled back, and this does nothing.
    /// </summary>
    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (_commitFailed)
        {
            return;
        }

        EnsureActive();
        _manager.EnterTransactionGuard();
        try
        {
            try
            {
                await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                _completed = true;
                _logger.TransactionRolledBack();
                await EndQuietlyAsync().ConfigureAwait(false);
                throw;
            }

            _completed = true;
            _logger.TransactionRolledBack();
            await EndAsync().ConfigureAwait(false);
        }
        finally
        {
            await _manager.ExitGuardAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Creates a savepoint to roll back to later (TX-6). Supported by SQL Server and PostgreSQL.</summary>
    public async Task CreateSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureSavepointsUsable(name);
        _manager.EnterTransactionGuard();
        try
        {
            await _transaction.SaveAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // A failed savepoint statement aborts a PostgreSQL transaction.
            _mayBeAborted = true;
            throw;
        }
        finally
        {
            await _manager.ExitGuardAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Rolls back everything done after the savepoint; the transaction stays active (TX-6).</summary>
    public async Task RollbackToSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureSavepointsUsable(name);
        _manager.EnterTransactionGuard();
        try
        {
            await _transaction.RollbackAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _mayBeAborted = true;
            throw;
        }
        finally
        {
            await _manager.ExitGuardAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Releases (forgets) a savepoint (TX-6). A no-op on SQL Server, which has no release statement.</summary>
    public async Task ReleaseSavepointAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureSavepointsUsable(name);
        _manager.EnterTransactionGuard();
        try
        {
            await _transaction.ReleaseAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _mayBeAborted = true;
            throw;
        }
        finally
        {
            await _manager.ExitGuardAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Rolls back the transaction unless it was committed, and releases its connection. Throws
    /// <see cref="InvalidOperationException"/> when an operation still runs in the transaction; it then ends when that
    /// operation does.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_external)
        {
            Detach();
            return;
        }

        if (!BeginDispose())
        {
            return;
        }

        try
        {
            await EndAsync().ConfigureAwait(false);
        }
        finally
        {
            await _manager.ExitGuardAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc cref="DisposeAsync"/>
    public void Dispose()
    {
        if (_external)
        {
            Detach();
            return;
        }

        if (!BeginDispose())
        {
            return;
        }

        try
        {
            End();
        }
        finally
        {
            _manager.ExitGuard();
        }
    }

    /// <summary>Ends the transaction disposed while an operation held the guard; called when it releases it (W-4).</summary>
    internal async ValueTask EndDeferredAsync()
    {
        try
        {
            await EndAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is DbException or InvalidOperationException)
        {
            // The operation's own outcome matters more; a broken connection rolls back on the server anyway.
        }
    }

    /// <inheritdoc cref="EndDeferredAsync"/>
    internal void EndDeferred()
    {
        try
        {
            End();
        }
        catch (Exception e) when (e is DbException or InvalidOperationException)
        {
            // As in EndDeferredAsync.
        }
    }

    /// <summary>
    /// Starts disposing: <see langword="false"/> when there is nothing to do. Throws when an operation holds the guard
    /// (W-4): disposing the DbTransaction then would use the connection under that operation's command, so the
    /// transaction is detached from the context now and ended when the operation releases the guard.
    /// </summary>
    private bool BeginDispose()
    {
        if (_disposeRequested || Volatile.Read(ref _ended) != 0)
        {
            return false;
        }

        _disposeRequested = true;
        if (!_completed)
        {
            _completed = true;
            _logger.TransactionRolledBack();
        }

        if (!_manager.TryEnterGuardForEnd(this))
        {
            _manager.OnTransactionEnded(this);
            throw new InvalidOperationException(DisposedWhileBusy);
        }

        return true;
    }

    /// <summary>Detaches the transaction from the context and releases it; disposing an uncommitted DbTransaction rolls back.</summary>
    private async ValueTask EndAsync()
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0)
        {
            return;
        }

        _manager.OnTransactionEnded(this);
        if (_external)
        {
            return;
        }

        try
        {
            await _transaction.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await ConnectionManager.ReleaseTransactionConnectionAsync(_connection, _ownsConnection, _closeConnection).ConfigureAwait(false);
        }
    }

    /// <inheritdoc cref="EndAsync"/>
    private void End()
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0)
        {
            return;
        }

        _manager.OnTransactionEnded(this);
        if (_external)
        {
            return;
        }

        try
        {
            _transaction.Dispose();
        }
        finally
        {
            if (_ownsConnection)
            {
                _connection.Dispose();
            }
            else if (_closeConnection)
            {
                _connection.Close();
            }
        }
    }

    private async ValueTask RollbackQuietlyAsync()
    {
        try
        {
            await _transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is DbException or InvalidOperationException)
        {
            // Already completed by the database or the provider, or the connection is broken.
        }
    }

    private async ValueTask EndQuietlyAsync()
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

        if (_completed || _disposeRequested || Volatile.Read(ref _ended) != 0)
        {
            throw new InvalidOperationException(
                "EF Micro: the transaction has already ended: it was committed, rolled back or disposed, or the context stopped using it (UseTransaction).");
        }
    }
}
