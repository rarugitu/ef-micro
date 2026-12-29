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
/// guard rejects overlapping operations (TX-3). Inside an ambient <see cref="System.Transactions.TransactionScope"/> each
/// operation opens its own enlisted connection, and a guard per ambient transaction rejects overlapping operations in
/// the same transaction (a second connection would not see the first one's uncommitted rows, could wait on its locks,
/// or make the transaction distributed). User-supplied connections are never disposed; their state is restored.
/// </summary>
internal sealed class ConnectionManager(MicroContext context) : IConnectionManager
{
    /// <summary>The transaction every operation uses: started with BeginTransactionAsync, or an external one (UseTransaction).</summary>
    private MicroTransaction? _transaction;
    private const int Idle = 0;
    private const int Busy = 1;

    /// <summary>Busy, and the transaction was disposed meanwhile: the operation's lease ends it on release (W-4).</summary>
    private const int BusyEndRequested = 2;

    private HashSet<System.Transactions.Transaction>? _busyAmbientTransactions;
    private MicroTransaction? _pendingEnd;
    private int _busy;

    public MicroTransaction? CurrentTransaction => _transaction;

    public DbTransaction? ExternalTransaction => _transaction is { IsExternal: true } external ? external.Inner : null;

    internal Providers.DatabaseProvider Provider => context.Options.Provider!;

    public async ValueTask<ConnectionLease> LeaseAsync(CancellationToken cancellationToken)
    {
        context.CheckDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (_transaction is { } active)
        {
            // Resolve the connection before taking the guard: a completed external transaction has no connection, and
            // throwing after EnterGuard would leave the guard held and block every later operation on this context.
            var transaction = active.Inner;
            var transactionConnection = GetConnection(transaction);
            EnterGuard(inTransaction: true);
            return new ConnectionLease(this, transactionConnection, transaction, LeaseKind.Shared, AmbientEnlistment.None, owner: active);
        }

        var provider = context.Options.Provider!;
        var ambient = System.Transactions.Transaction.Current;
        if (provider.Connection is { } userConnection)
        {
            EnterGuard(inTransaction: ambient is not null && WillBeEnlisted(provider, userConnection));
            try
            {
                var wasClosed = userConnection.State != ConnectionState.Open;
                AmbientEnlistment enlistment;
                if (wasClosed)
                {
                    await userConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
                    enlistment = ambient is null ? AmbientEnlistment.None : AmbientEnlistment.OnOpen;
                }
                else
                {
                    enlistment = EnlistInAmbientTransaction(userConnection, ambient);
                }

                return new ConnectionLease(this, userConnection, null, wasClosed ? LeaseKind.SharedCloseOnRelease : LeaseKind.Shared, enlistment, ambient: ambient);
            }
            catch
            {
                await ExitGuardAsync().ConfigureAwait(false);
                throw;
            }
        }

        DbConnection? connection = null;
        System.Transactions.Transaction? guarded = null;
        try
        {
            connection = CreateConnection(provider);
            guarded = EnterAmbientGuardIfEnlisting(provider, connection, ambient);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }

            ExitAmbientGuard(guarded);
            throw;
        }

        return new ConnectionLease(this, connection, null, LeaseKind.Owned, ambient is null ? AmbientEnlistment.None : AmbientEnlistment.OnOpen, guarded, ambient: ambient);
    }

    public ConnectionLease Lease()
    {
        context.CheckDisposed();
        if (_transaction is { } active)
        {
            // Resolve the connection before taking the guard: a completed external transaction has no connection, and
            // throwing after EnterGuard would leave the guard held and block every later operation on this context.
            var transaction = active.Inner;
            var transactionConnection = GetConnection(transaction);
            EnterGuard(inTransaction: true);
            return new ConnectionLease(this, transactionConnection, transaction, LeaseKind.Shared, AmbientEnlistment.None, owner: active);
        }

        var provider = context.Options.Provider!;
        var ambient = System.Transactions.Transaction.Current;
        if (provider.Connection is { } userConnection)
        {
            EnterGuard(inTransaction: ambient is not null && WillBeEnlisted(provider, userConnection));
            try
            {
                var wasClosed = userConnection.State != ConnectionState.Open;
                AmbientEnlistment enlistment;
                if (wasClosed)
                {
                    userConnection.Open();
                    enlistment = ambient is null ? AmbientEnlistment.None : AmbientEnlistment.OnOpen;
                }
                else
                {
                    enlistment = EnlistInAmbientTransaction(userConnection, ambient);
                }

                return new ConnectionLease(this, userConnection, null, wasClosed ? LeaseKind.SharedCloseOnRelease : LeaseKind.Shared, enlistment, ambient: ambient);
            }
            catch
            {
                ExitGuard();
                throw;
            }
        }

        DbConnection? connection = null;
        System.Transactions.Transaction? guarded = null;
        try
        {
            connection = CreateConnection(provider);
            guarded = EnterAmbientGuardIfEnlisting(provider, connection, ambient);
            connection.Open();
        }
        catch
        {
            connection?.Dispose();
            ExitAmbientGuard(guarded);
            throw;
        }

        return new ConnectionLease(this, connection, null, LeaseKind.Owned, ambient is null ? AmbientEnlistment.None : AmbientEnlistment.OnOpen, guarded, ambient: ambient);
    }

    public async Task<MicroTransaction> BeginTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        context.CheckDisposed();
        if (_transaction is not null)
        {
            throw new InvalidOperationException(
                "EF Micro: the context already has an active transaction. Commit or dispose it before beginning another one (nested transactions are not supported).");
        }

        // Not while an operation holds the guard: it may run on the user connection, or in a transaction that was
        // disposed under it and ends only when it does (W-4).
        EnterGuard(inTransaction: true);
        try
        {
            _transaction = await StartTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);
            return _transaction;
        }
        finally
        {
            await ExitGuardAsync().ConfigureAwait(false);
        }
    }

    private async Task<MicroTransaction> StartTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        var provider = context.Options.Provider!;
        DbConnection connection;
        bool ownsConnection;
        var closeOnEnd = false;
        if (provider.Connection is { } userConnection)
        {
            connection = userConnection;
            ownsConnection = false;
            ThrowIfInAmbientTransaction(provider, connection);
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
                ThrowIfInAmbientTransaction(provider, connection);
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

        // Other code can run commands on a user-supplied connection, and interceptors get every command (and so its
        // connection): EF Micro cannot see whether those failed, so committing such a transaction checks it (W-2).
        var exposed = !ownsConnection || context.Options.Interceptors.Count > 0;
        return new MicroTransaction(this, dbTransaction, connection, ownsConnection, closeOnEnd, context.Options.Logger, mayBeAborted: exposed);
    }

    /// <summary>
    /// TX-5: no transaction of its own on a connection that takes part in a <see cref="System.Transactions.TransactionScope"/>
    /// (as in EF Core). Npgsql refuses it, but SqlClient does not: rolling it back there ends the scope's transaction as
    /// well, and the scope's later writes would commit on their own.
    /// </summary>
    private static void ThrowIfInAmbientTransaction(Providers.DatabaseProvider provider, DbConnection connection)
    {
        if (System.Transactions.Transaction.Current is not null && WillBeEnlisted(provider, connection))
        {
            throw new InvalidOperationException(
                "EF Micro: BeginTransactionAsync cannot start a transaction inside a TransactionScope, whose transaction the operations of this context already run in (TX-5). "
                + "Complete or dispose the scope first, begin the transaction in a scope created with TransactionScopeOption.Suppress, or use a connection with Enlist=false.");
        }
    }

    public void UseTransaction(DbTransaction? transaction)
    {
        context.CheckDisposed();
        if (_transaction is { IsExternal: false })
        {
            throw new InvalidOperationException("EF Micro: UseTransaction cannot be called while a transaction started with BeginTransactionAsync is active.");
        }

        if (transaction is null)
        {
            _transaction?.Detach();
            return;
        }

        if (_transaction is { } current && ReferenceEquals(current.Inner, transaction))
        {
            return;
        }

        if (transaction.Connection is null)
        {
            throw new InvalidOperationException("EF Micro: the transaction passed to UseTransaction has already completed (its Connection is null).");
        }

        if (context.Options.Provider!.Connection is { } configured && !ReferenceEquals(configured, transaction.Connection))
        {
            throw new InvalidOperationException(
                "EF Micro: the transaction passed to UseTransaction belongs to a different connection than the DbConnection this context was configured with. Begin the transaction on that connection.");
        }

        _transaction?.Detach();
        _transaction = MicroTransaction.ForExternal(this, transaction, context.Options.Logger);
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

    /// <summary>Releases the guard, ending a transaction that was disposed while the guard was held (W-4).</summary>
    internal void ExitGuard()
    {
        if (Interlocked.CompareExchange(ref _busy, Idle, Busy) != BusyEndRequested)
        {
            return;
        }

        try
        {
            Interlocked.Exchange(ref _pendingEnd, null)?.EndDeferred();
        }
        finally
        {
            Volatile.Write(ref _busy, Idle);
        }
    }

    /// <inheritdoc cref="ExitGuard"/>
    internal ValueTask ExitGuardAsync()
        => Interlocked.CompareExchange(ref _busy, Idle, Busy) == BusyEndRequested ? EndPendingAsync() : default;

    /// <summary>Takes the guard for a transaction operation (commit, rollback, savepoints): it must not overlap others (TX-3).</summary>
    internal void EnterTransactionGuard() => EnterGuard(inTransaction: true);

    /// <summary>
    /// W-4: takes the guard to end <paramref name="transaction"/>. Returns <see langword="false"/> when an operation holds
    /// it (its command may be running on the connection right now, on another thread): the transaction then ends when
    /// that operation releases the guard, and the caller must not touch the connection.
    /// </summary>
    internal bool TryEnterGuardForEnd(MicroTransaction transaction)
    {
        while (true)
        {
            switch (Interlocked.CompareExchange(ref _busy, Busy, Idle))
            {
                case Idle:
                    return true;
                case Busy:
                    Volatile.Write(ref _pendingEnd, transaction);
                    if (Interlocked.CompareExchange(ref _busy, BusyEndRequested, Busy) == Busy)
                    {
                        return false;
                    }

                    // The operation ended in between: try again.
                    Volatile.Write(ref _pendingEnd, null);
                    break;
                default:
                    // An end is already pending. It is this transaction's own only: BeginTransactionAsync cannot start
                    // another one while the guard is held, and a transaction asks once (MicroTransaction.BeginDispose).
                    System.Diagnostics.Debug.Assert(ReferenceEquals(Volatile.Read(ref _pendingEnd), transaction), "Only one transaction can wait to end.");
                    return false;
            }
        }
    }

    private async ValueTask EndPendingAsync()
    {
        try
        {
            if (Interlocked.Exchange(ref _pendingEnd, null) is { } transaction)
            {
                await transaction.EndDeferredAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            Volatile.Write(ref _busy, Idle);
        }
    }

    /// <summary>Releases the guard of the ambient transaction an operation ran in (W-6); a no-op for <see langword="null"/>.</summary>
    internal void ExitAmbientGuard(System.Transactions.Transaction? ambient)
    {
        if (ambient is null || Volatile.Read(ref _busyAmbientTransactions) is not { } busy)
        {
            return;
        }

        lock (busy)
        {
            busy.Remove(ambient);
        }
    }

    /// <summary>
    /// TX-5: connections opened inside a <see cref="System.Transactions.TransactionScope"/> enlist automatically. A
    /// user-supplied connection that was already open does not, so it is enlisted explicitly (a no-op when it already is).
    /// </summary>
    private static AmbientEnlistment EnlistInAmbientTransaction(DbConnection connection, System.Transactions.Transaction? ambient)
    {
        if (ambient is null)
        {
            return AmbientEnlistment.None;
        }

        connection.EnlistTransaction(ambient);
        return AmbientEnlistment.Explicit;
    }

    private static DbConnection GetConnection(DbTransaction transaction)
        => transaction.Connection
           ?? throw new InvalidOperationException("EF Micro: the active transaction has already completed. Dispose it or call UseTransaction(null).");

    private static DbConnection CreateConnection(Providers.DatabaseProvider provider)
        => provider.DataSource?.CreateConnection() ?? provider.CreateConnection();

    private void EnterGuard(bool inTransaction)
    {
        if (Interlocked.CompareExchange(ref _busy, Busy, Idle) != Idle)
        {
            throw new InvalidOperationException(
                inTransaction
                    ? SecondOperationInTransaction
                    : "A second operation was started on this context instance while it uses a user-supplied DbConnection. Operations on one connection cannot overlap; await each operation before starting the next one.");
        }
    }

    private const string SecondOperationInTransaction =
        "A second operation was started on this context instance while a transaction is active. Operations in a transaction share one connection, so await each operation before starting the next one (TX-3).";

    /// <summary>
    /// Takes the per-scope guard (W-6) for a new connection that will enlist in <paramref name="ambient"/> when opened,
    /// and returns the transaction to release it for. A connection that does not enlist (<c>Enlist=false</c>) runs
    /// outside the scope, as without one, so operations on such connections may overlap (CTX-4).
    /// </summary>
    private System.Transactions.Transaction? EnterAmbientGuardIfEnlisting(
        Providers.DatabaseProvider provider,
        DbConnection connection,
        System.Transactions.Transaction? ambient)
    {
        if (ambient is null || !provider.EnlistsInAmbientTransaction(connection))
        {
            return null;
        }

        EnterAmbientGuard(ambient);
        return ambient;
    }

    /// <summary>Whether a user connection runs in the ambient transaction: an open one is enlisted explicitly, a closed one when it opens.</summary>
    private static bool WillBeEnlisted(Providers.DatabaseProvider provider, DbConnection connection)
        => connection.State == ConnectionState.Open || provider.EnlistsInAmbientTransaction(connection);

    /// <summary>
    /// W-6: operations in one ambient transaction must not overlap. Each opens its own connection, so a second one
    /// would not see the first one's uncommitted rows, could wait on its locks, or make the transaction distributed.
    /// Operations in other ambient transactions, or in none, are not affected (CTX-4).
    /// </summary>
    private void EnterAmbientGuard(System.Transactions.Transaction ambient)
    {
        var busy = Volatile.Read(ref _busyAmbientTransactions)
                   ?? Interlocked.CompareExchange(ref _busyAmbientTransactions, [], null)
                   ?? _busyAmbientTransactions!;
        lock (busy)
        {
            if (!busy.Add(ambient))
            {
                throw new InvalidOperationException(
                    "A second operation was started on this context instance while a transaction is active (an ambient TransactionScope). Each operation in the scope uses its own enlisted connection, "
                    + "and overlapping ones would need a second connection in the same transaction, so await each operation before starting the next one (TX-3).");
            }
        }
    }
}

internal enum LeaseKind
{
    /// <summary>The connection was opened for this operation and is disposed afterwards (releasing the ambient guard, W-6).</summary>
    Owned,

    /// <summary>A shared (transaction or user) connection; release only exits the guard.</summary>
    Shared,

    /// <summary>A user connection opened for this operation; closed again afterwards to restore its state.</summary>
    SharedCloseOnRelease,
}

/// <summary>How a leased connection relates to the ambient <see cref="System.Transactions.Transaction"/> (TX-5).</summary>
internal enum AmbientEnlistment
{
    /// <summary>No ambient transaction when the connection was leased.</summary>
    None,

    /// <summary>Opened inside the ambient transaction: enlisted unless its connection string says <c>Enlist=false</c>.</summary>
    OnOpen,

    /// <summary>Already open, and enlisted explicitly.</summary>
    Explicit,
}

/// <summary>A connection borrowed for one operation.</summary>
internal sealed class ConnectionLease : IDisposable, IAsyncDisposable
{
    private readonly ConnectionManager _manager;
    private readonly LeaseKind _kind;
    private readonly AmbientEnlistment _enlistment;
    private readonly System.Transactions.Transaction? _guardedAmbientTransaction;
    private readonly MicroTransaction? _owner;
    private readonly System.Transactions.Transaction? _ambient;
    private bool _released;
    private bool _clean;

    internal ConnectionLease(
        ConnectionManager manager,
        DbConnection connection,
        DbTransaction? transaction,
        LeaseKind kind,
        AmbientEnlistment enlistment,
        System.Transactions.Transaction? guardedAmbientTransaction = null,
        MicroTransaction? owner = null,
        System.Transactions.Transaction? ambient = null)
    {
        _manager = manager;
        Connection = connection;
        Transaction = transaction;
        _kind = kind;
        _enlistment = enlistment;
        _guardedAmbientTransaction = guardedAmbientTransaction;
        _owner = owner;
        _ambient = ambient;
    }

    public DbConnection Connection { get; }

    /// <summary>The transaction commands are enlisted in: the explicit or external one, or an implicit one (TX-1).</summary>
    public DbTransaction? Transaction { get; private set; }

    /// <summary>Whether the operation runs inside a user or explicit transaction (else multi-statement writes need their own, TX-1).</summary>
    public bool InTransaction => Transaction is not null;

    internal Providers.DatabaseProvider Provider => _manager.Provider;

    /// <summary>
    /// Makes a multi-statement write atomic as a whole (TX-1, WRT-2). Without a transaction an implicit one is started
    /// and committed by <see cref="AtomicWrite.CommitAsync"/>. Inside the user's transaction a savepoint is used instead,
    /// so a failure undoes only this write and leaves the user's transaction usable. When the connection is enlisted in
    /// an ambient <see cref="System.Transactions.TransactionScope"/> (TX-5) a savepoint is used too, sent as statements
    /// (<see cref="Providers.DatabaseProvider.SupportsSavepointsInAmbientTransaction"/>): on PostgreSQL a failed statement
    /// would otherwise abort the scope's transaction, and on SQL Server the statements of the range before the failing
    /// one would stay in it. Where no savepoint can be made (a provider without savepoint statements, or SQL Server in a
    /// distributed transaction) a failed range rolls the scope's transaction back, so none of its rows can be committed.
    /// A connection that did not enlist (<c>Enlist=false</c>) gets an implicit transaction like outside a scope.
    /// Disposing an uncommitted <see cref="AtomicWrite"/> rolls back.
    /// </summary>
    public async ValueTask<AtomicWrite> BeginAtomicWriteAsync(CancellationToken cancellationToken)
    {
        if (Transaction is { } transaction)
        {
            return await BeginSavepointAsync(transaction, cancellationToken).ConfigureAwait(false);
        }

        if (IsEnlistedInAmbientTransaction())
        {
            return await TryBeginAmbientSavepointAsync(cancellationToken).ConfigureAwait(false)
                   ?? new AtomicWrite(this, null, AtomicWriteKind.RollbackScopeOnFailure);
        }

        return await BeginImplicitAsync("InsertRangeAsync", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A savepoint in the ambient transaction the connection is enlisted in, or <see langword="null"/> where there can be none.</summary>
    private async ValueTask<AtomicWrite?> TryBeginAmbientSavepointAsync(CancellationToken cancellationToken)
    {
        if (!Provider.SupportsSavepointsInAmbientTransaction)
        {
            return null;
        }

        try
        {
            return await AtomicWrite.BeginSavepointStatementAsync(this, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (CommandCancellation.Explain(e, "a write", Provider, cancellationToken) is { } canceled)
        {
            throw canceled;
        }
        catch (DbException) when (!cancellationToken.IsCancellationRequested)
        {
            // SQL Server: "Cannot use SAVE TRANSACTION within a distributed transaction" (627). Should the transaction be
            // unusable instead, the write fails at its first statement and the scope rolls back.
            return null;
        }
    }

    private async ValueTask<AtomicWrite> BeginImplicitAsync(string operation, CancellationToken cancellationToken)
    {
        DbTransaction implicitTransaction;
        try
        {
            implicitTransaction = await Connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException e) when (_kind != LeaseKind.Owned)
        {
            // Npgsql: "A transaction is already in progress"; SqlClient: "does not support parallel transactions".
            throw UnregisteredTransaction(operation + " could not start its transaction", e);
        }

        Transaction = implicitTransaction;
        return new AtomicWrite(this, implicitTransaction, AtomicWriteKind.Implicit);
    }

    /// <summary>
    /// Protects a single-statement write inside the user's transaction with a savepoint, so a failure undoes only that
    /// write and the transaction stays usable: on PostgreSQL a failed statement otherwise aborts the whole transaction.
    /// Where the provider allows it the savepoint statements travel in the write's own command
    /// (<see cref="AtomicWrite.Wrap"/>), so a successful write costs no extra round trip. The same applies to a connection
    /// enlisted in an ambient <see cref="System.Transactions.TransactionScope"/>; there, without a
    /// <see cref="DbTransaction"/>, only providers that send savepoint statements can protect the write (SQL Server does
    /// not need it: a failed statement does not abort its transaction). Outside a transaction nothing is needed: one
    /// statement is atomic on its own, unless the command of <paramref name="operation"/> has a second one that must see
    /// the row as the first left it (<paramref name="needsTransaction"/>): that gets an implicit transaction, or a savepoint
    /// in the ambient one where there can be one.
    /// </summary>
    public ValueTask<AtomicWrite> BeginStatementSavepointAsync(bool needsTransaction, string operation, CancellationToken cancellationToken)
    {
        if (Transaction is not { } transaction)
        {
            if (needsTransaction)
            {
                return IsEnlistedInAmbientTransaction() ? BeginAmbientAsync() : BeginImplicitAsync(operation, cancellationToken);
            }

            return new ValueTask<AtomicWrite>(
                Provider.SupportsSavepointStatements && IsEnlistedInAmbientTransaction()
                    ? new AtomicWrite(this, null, AtomicWriteKind.SavepointInCommand)
                    : AtomicWrite.None);
        }

        return Provider.SupportsSavepointStatements
            ? new ValueTask<AtomicWrite>(new AtomicWrite(this, transaction, AtomicWriteKind.SavepointInCommand))
            : BeginSavepointAsync(transaction, cancellationToken);

        async ValueTask<AtomicWrite> BeginAmbientAsync()
            => await TryBeginAmbientSavepointAsync(cancellationToken).ConfigureAwait(false) ?? AtomicWrite.None;
    }

    /// <summary>
    /// The exception to throw instead of <paramref name="exception"/>, raised while executing a command of
    /// <paramref name="operation"/>: an <see cref="OperationCanceledException"/> when the caller cancelled it. W-13: or an
    /// explanation when it may mean that the user-supplied connection has a transaction EF Micro was
    /// not given (<c>UseTransaction</c>): an <see cref="InvalidOperationException"/> on a connection that was
    /// already open, outside any transaction EF Micro knows about, from a provider that requires the transaction on
    /// every command (<see cref="Providers.DatabaseProvider.RequiresTransactionOnCommands"/>, SqlClient). Otherwise
    /// <see langword="null"/>. Costs nothing until a command fails.
    /// </summary>
    public Exception? ExplainCommandError(Exception exception, string operation, CancellationToken cancellationToken = default)
        => CommandCancellation.Explain(exception, operation, Provider, cancellationToken) is { } canceled
            ? canceled
            : exception is InvalidOperationException
           && _kind == LeaseKind.Shared
           && Transaction is null
           && _enlistment == AmbientEnlistment.None
           && Provider.RequiresTransactionOnCommands
            ? UnregisteredTransaction(operation + " could not run its command", exception)
            : null;

    /// <summary>
    /// The provider's message is kept: the same exception type also reports other misuse of the connection (another
    /// reader still open on it), which only the message tells apart (and providers localize it). Such client-side
    /// messages carry no data.
    /// </summary>
    private static InvalidOperationException UnregisteredTransaction(string what, Exception inner)
        => new(
            $"EF Micro: {what} on the DbConnection this context was configured with: {inner.Message.TrimEnd()} "
            + "If the connection has a transaction that EF Micro does not know about, pass it to UseTransaction(transaction) so EF Micro's commands run in it (TX-4).",
            inner);

    internal void EndImplicitTransaction() => Transaction = null;

    /// <summary>
    /// Marks the operation as finished cleanly: every command it ran succeeded, or a savepoint undid the failure, so
    /// none can have aborted the transaction. Call it after the last command (for a query: after its reader is closed).
    /// A lease in a <see cref="MicroTransaction"/> released without it marks the transaction as possibly aborted, and
    /// committing it then checks first (on PostgreSQL a failed command silently turns <c>COMMIT</c> into a rollback, W-2).
    /// Only a transaction with no such mark commits in a single round trip.
    /// </summary>
    public void Complete() => _clean = true;

    /// <summary>The ambient transaction the connection was leased in, if any.</summary>
    internal System.Transactions.Transaction? Ambient => _ambient;

    private bool IsEnlistedInAmbientTransaction()
        => _enlistment switch
        {
            AmbientEnlistment.Explicit => true,
            AmbientEnlistment.OnOpen => Provider.EnlistsInAmbientTransaction(Connection),
            _ => false,
        };

    private async ValueTask<AtomicWrite> BeginSavepointAsync(DbTransaction transaction, CancellationToken cancellationToken)
    {
        // DbTransaction.SupportsSavepoints is not reliable (SqlClient reports false but implements Save), so try.
        try
        {
            await transaction.SaveAsync(AtomicWrite.SavepointName, cancellationToken).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            return AtomicWrite.None;
        }

        return new AtomicWrite(this, transaction, AtomicWriteKind.Savepoint);
    }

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
        System.Transactions.Transaction? abortedScope = null;
        if (!_clean)
        {
            _owner?.MarkMayBeAborted();
            abortedScope = ScopeTransactionIfAborted();
        }

        try
        {
            switch (_kind)
            {
                case LeaseKind.Owned:
                    try
                    {
                        Connection.Dispose();
                    }
                    finally
                    {
                        _manager.ExitAmbientGuard(_guardedAmbientTransaction);
                    }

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
        finally
        {
            Doom(abortedScope);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_released)
        {
            return;
        }

        _released = true;
        System.Transactions.Transaction? abortedScope = null;
        if (!_clean)
        {
            _owner?.MarkMayBeAborted();
            abortedScope = await ScopeTransactionIfAbortedAsync().ConfigureAwait(false);
        }

        try
        {
            switch (_kind)
            {
                case LeaseKind.Owned:
                    try
                    {
                        await Connection.DisposeAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        _manager.ExitAmbientGuard(_guardedAmbientTransaction);
                    }

                    break;
                case LeaseKind.SharedCloseOnRelease:
                    try
                    {
                        await Connection.CloseAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        await _manager.ExitGuardAsync().ConfigureAwait(false);
                    }

                    break;
                default:
                    await _manager.ExitGuardAsync().ConfigureAwait(false);
                    break;
            }
        }
        finally
        {
            Doom(abortedScope);
        }
    }

    /// <summary>
    /// After an operation that did not end cleanly on a connection enlisted in a <see cref="System.Transactions.TransactionScope"/>:
    /// the scope's transaction when the database aborted it (PostgreSQL after a failed statement). EF Micro does not run
    /// that transaction's commit, and completing the scope would otherwise commit nothing without an error (W-2).
    /// </summary>
    private System.Transactions.Transaction? ScopeTransactionIfAborted()
    {
        if (_ambient is null || Transaction is not null || !IsEnlistedInAmbientTransaction())
        {
            return null;
        }

        try
        {
            return Provider.IsTransactionAborted(Connection) ? _ambient : null;
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or System.Transactions.TransactionException)
        {
            // A broken connection: the scope's commit fails on its own.
            return null;
        }
    }

    /// <inheritdoc cref="ScopeTransactionIfAborted"/>
    private async ValueTask<System.Transactions.Transaction?> ScopeTransactionIfAbortedAsync()
    {
        if (_ambient is null || Transaction is not null || !IsEnlistedInAmbientTransaction())
        {
            return null;
        }

        try
        {
            return await Provider.IsTransactionAbortedAsync(Connection, CancellationToken.None).ConfigureAwait(false) ? _ambient : null;
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or System.Transactions.TransactionException)
        {
            return null;
        }
    }

    /// <summary>Rolls back the scope's aborted transaction, so completing the scope throws <see cref="System.Transactions.TransactionAbortedException"/>.</summary>
    private static void Doom(System.Transactions.Transaction? scopeTransaction)
        => RollBackScope(
            scopeTransaction,
            "EF Micro: a command in this TransactionScope failed, and the database then aborted the whole transaction (PostgreSQL does after any failed command, "
            + "SQL Server after some errors, such as a failed conversion or any error under XACT_ABORT ON), so nothing in it can be committed. The scope's transaction "
            + "has been rolled back, so later operations in the scope fail and completing it throws. EF Micro's own writes undo their failures through a savepoint "
            + "where they can; a failed query, ExecuteUpdate or ExecuteDelete is not undone.");

    /// <summary>
    /// Rolls back <paramref name="scopeTransaction"/> (a no-op for <see langword="null"/> or an ended transaction), so
    /// completing the scope throws <see cref="System.Transactions.TransactionAbortedException"/> with
    /// <paramref name="reason"/> as the inner exception's message.
    /// </summary>
    internal static void RollBackScope(System.Transactions.Transaction? scopeTransaction, string reason)
    {
        if (scopeTransaction is null)
        {
            return;
        }

        try
        {
            scopeTransaction.Rollback(new InvalidOperationException(reason));
        }
        catch (System.Transactions.TransactionException)
        {
            // Already ended.
        }
    }
}

internal enum AtomicWriteKind
{
    /// <summary>Nothing to do: no transaction, an ambient one for a single-statement write, or a user transaction without savepoint support.</summary>
    None,

    /// <summary>An implicit transaction owned by the write.</summary>
    Implicit,

    /// <summary>A savepoint in the user's transaction, created with <see cref="DbTransaction.SaveAsync"/>.</summary>
    Savepoint,

    /// <summary>
    /// A savepoint in the user's (or the ambient) transaction whose <c>SAVEPOINT</c> and <c>RELEASE SAVEPOINT</c>
    /// statements are sent in the write's own command (<see cref="AtomicWrite.Wrap"/>); only a failure costs a round trip.
    /// </summary>
    SavepointInCommand,

    /// <summary>
    /// A savepoint in the ambient transaction of an enlisted connection, which has no <see cref="DbTransaction"/> to call
    /// <see cref="DbTransaction.SaveAsync"/> on: created, released and rolled back to with savepoint statements.
    /// </summary>
    SavepointStatements,

    /// <summary>
    /// A multi-statement write on a connection enlisted in an ambient transaction that has no savepoint (the provider
    /// has no savepoint statements, or the database refused one: SQL Server in a distributed transaction). A failure
    /// rolls the ambient transaction back, so the statements that succeeded before it cannot be committed.
    /// </summary>
    RollbackScopeOnFailure,
}

/// <summary>
/// The atomicity of one write: an implicit transaction or a savepoint (see <see cref="ConnectionLease.BeginAtomicWriteAsync"/>
/// and <see cref="ConnectionLease.BeginStatementSavepointAsync"/>). Disposing it without <see cref="CommitAsync"/> undoes
/// the write.
/// </summary>
internal sealed class AtomicWrite : IAsyncDisposable
{
    public const string SavepointName = "__EFMicroSavepoint";

    /// <summary>
    /// Nothing to do (no transaction, an ambient one, or no savepoint support). Shared by every operation on every
    /// thread, so it never changes: <see cref="Fail"/>, <see cref="Executed"/>, <see cref="CommitAsync"/> and <see cref="DisposeAsync"/> ignore it.
    /// </summary>
    internal static readonly AtomicWrite None = new(null, null, AtomicWriteKind.None);

    private readonly ConnectionLease? _lease;
    private readonly DbTransaction? _transaction;
    private readonly AtomicWriteKind _kind;
    private bool _completed;
    private bool _releasesLater;
    private bool _executed;
    private Exception? _failure;

    internal AtomicWrite(ConnectionLease? lease, DbTransaction? transaction, AtomicWriteKind kind)
    {
        _lease = lease;
        _transaction = transaction;
        _kind = kind;
    }

    /// <summary>Creates a <see cref="AtomicWriteKind.SavepointStatements"/> savepoint on the lease's connection.</summary>
    internal static async ValueTask<AtomicWrite> BeginSavepointStatementAsync(ConnectionLease lease, CancellationToken cancellationToken)
    {
        await ExecuteAsync(lease, lease.Provider.CreateSavepointSql(SavepointName), cancellationToken).ConfigureAwait(false);
        return new AtomicWrite(lease, null, AtomicWriteKind.SavepointStatements);
    }

    /// <summary>The command text to send: for <see cref="AtomicWriteKind.SavepointInCommand"/> between <c>SAVEPOINT</c> and <c>RELEASE SAVEPOINT</c>.</summary>
    /// <param name="commandText">The write.</param>
    /// <param name="releaseLater">
    /// Whether the call can still fail after the command succeeded (a value converter runs on what it returned). The
    /// savepoint must survive the command then, so <see cref="CommitAsync"/> releases it, with one more round trip.
    /// </param>
    public string Wrap(string commandText, bool releaseLater = false)
    {
        if (_kind != AtomicWriteKind.SavepointInCommand)
        {
            return commandText;
        }

        var provider = _lease!.Provider;
        var wrapped = provider.CreateSavepointSql(SavepointName) + "\n" + commandText;
        _releasesLater = releaseLater;
        return releaseLater ? wrapped : wrapped + "\n" + provider.ReleaseSavepointSql(SavepointName);
    }

    /// <summary>
    /// Records that the wrapped command ran without a database error. Whatever fails from now on is not one, but the
    /// savepoint exists if it was not released by the command.
    /// </summary>
    public void Executed()
    {
        if (_kind != AtomicWriteKind.None)
        {
            _executed = true;
        }
    }

    /// <summary>
    /// Records why the write failed. Call it before disposing: with <see cref="AtomicWriteKind.SavepointInCommand"/> the
    /// savepoint exists only when the command reached the database, and rolling back to a savepoint that does not exist
    /// would itself abort a PostgreSQL transaction.
    /// </summary>
    public void Fail(Exception exception)
    {
        if (_kind != AtomicWriteKind.None)
        {
            _failure ??= exception;
        }
    }

    /// <summary>
    /// Commits the implicit transaction or releases the savepoint. The release ignores <paramref name="cancellationToken"/>:
    /// the write is done, and an exception would tell the caller it was not.
    /// </summary>
    public async ValueTask CommitAsync(CancellationToken cancellationToken)
    {
        if (_completed || _kind == AtomicWriteKind.None)
        {
            return;
        }

        _completed = true;
        switch (_kind)
        {
            case AtomicWriteKind.Implicit:
                try
                {
                    await _transaction!.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _lease!.EndImplicitTransaction();
                    await _transaction!.DisposeAsync().ConfigureAwait(false);
                }

                break;
            case AtomicWriteKind.Savepoint:
                await _transaction!.ReleaseAsync(SavepointName, CancellationToken.None).ConfigureAwait(false);
                break;
            case AtomicWriteKind.SavepointInCommand when _releasesLater:
            case AtomicWriteKind.SavepointStatements:
                // SQL Server has no release statement: its savepoints end with the transaction.
                if (_lease!.Provider.ReleaseSavepointSql(SavepointName) is { Length: > 0 } release)
                {
                    await ExecuteAsync(_lease, release, CancellationToken.None).ConfigureAwait(false);
                }

                break;
        }
    }

    /// <summary>
    /// Undoes the write when <see cref="CommitAsync"/> was not called, and forgets the savepoint. Rollback errors are
    /// swallowed so the original error surfaces.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_completed || _kind == AtomicWriteKind.None)
        {
            return;
        }

        _completed = true;
        switch (_kind)
        {
            case AtomicWriteKind.Implicit:
                try
                {
                    await _transaction!.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception e) when (e is DbException or InvalidOperationException)
                {
                    // The connection may be broken; disposing it rolls back on the server.
                }
                finally
                {
                    _lease!.EndImplicitTransaction();
                    await _transaction!.DisposeAsync().ConfigureAwait(false);
                }

                break;
            case AtomicWriteKind.Savepoint:
                try
                {
                    await _transaction!.RollbackAsync(SavepointName, CancellationToken.None).ConfigureAwait(false);
                    await _transaction.ReleaseAsync(SavepointName, CancellationToken.None).ConfigureAwait(false);

                    // The savepoint undid the failure: the transaction is usable again.
                    _lease!.Complete();
                }
                catch (Exception e) when (e is DbException or InvalidOperationException)
                {
                    // E.g. SQL Server doomed the whole transaction; the user's rollback handles it.
                }

                break;
            case AtomicWriteKind.SavepointInCommand when ReachedDatabase(_failure) || (_releasesLater && _executed):
            case AtomicWriteKind.SavepointStatements:
                var provider = _lease!.Provider;
                try
                {
                    await ExecuteAsync(_lease, provider.RollbackToSavepointSql(SavepointName) + "\n" + provider.ReleaseSavepointSql(SavepointName), CancellationToken.None)
                        .ConfigureAwait(false);
                    _lease.Complete();
                }
                catch (Exception e) when (e is DbException or InvalidOperationException)
                {
                    // The savepoint statement itself failed (the transaction was already aborted or, on SQL Server, rolled
                    // back) or the connection broke: the lease is not clean, so it checks the scope's transaction and rolls
                    // it back when it was aborted; an explicit transaction stays failed, and committing it throws.
                }

                break;
            case AtomicWriteKind.RollbackScopeOnFailure:
                ConnectionLease.RollBackScope(
                    _lease!.Ambient,
                    "EF Micro: InsertRangeAsync failed in this TransactionScope after some of its rows may have been written, and the scope's transaction "
                    + "could not get a savepoint to undo them (SQL Server allows none in a distributed transaction). The scope's transaction has been rolled back, "
                    + "so that a part of the range cannot be committed.");

                // Nothing is left to check: the scope's transaction has ended.
                _lease.Complete();
                break;
        }
    }

    private static async Task ExecuteAsync(ConnectionLease lease, string sql, CancellationToken cancellationToken)
    {
        await using var command = lease.CreateCommand(sql, lease.Provider.CommandTimeout);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the failed command was executed by the database: a database error (it carries a SQLSTATE) or a command
    /// timeout. Errors raised before sending (interceptors, parameter values, a cancellation before the start) are not.
    /// </summary>
    private static bool ReachedDatabase(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is TimeoutException || e is DbException { SqlState.Length: > 0 })
            {
                return true;
            }
        }

        return false;
    }
}
