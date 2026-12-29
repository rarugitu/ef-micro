using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Storage;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.Providers;

/// <summary>
/// The provider SPI (ARCHITECTURE.md §7, PRV-3): dialect, type mapping, SQL generation and translators, plus the
/// connection source configured with <c>UseSqlServer</c>/<c>UseNpgsql</c> (CTX-5). One instance per options instance;
/// dialect services must be stateless and may be shared.
/// </summary>
[Experimental("EFMICRO001")]
public abstract class DatabaseProvider
{
    private SqlExpressionFactory? _sqlExpressionFactory;

    /// <summary>A short provider name, e.g. <c>SqlServer</c> or <c>PostgreSql</c>.</summary>
    public abstract string Name { get; }

    /// <summary>The maximum number of parameters in one command.</summary>
    public abstract int MaxParameterCount { get; }

    /// <summary>Whether predicates can be projected as values directly (false on SQL Server, which needs CASE).</summary>
    public abstract bool SupportsBooleanPredicatesInProjection { get; }

    /// <summary>
    /// Whether an aggregate argument or a GROUP BY key may contain a subquery (false on SQL Server: Msg 130 and 144).
    /// When false, aggregates over a query compute the value in a derived table first, and the other cases are
    /// translation errors.
    /// </summary>
    public virtual bool SupportsSubqueriesInAggregates => true;

    /// <summary>Creates a new, closed connection when neither a data source nor a user connection is configured.</summary>
    public abstract DbConnection CreateConnection();

    /// <summary>The configured data source (e.g. <c>NpgsqlDataSource</c>), if any.</summary>
    public virtual DbDataSource? DataSource => null;

    /// <summary>A user-supplied connection. EF Micro never disposes it and restores its state (CTX-5, TX-4).</summary>
    public virtual DbConnection? Connection => null;

    /// <summary>The command timeout in seconds, or <see langword="null"/> for the ADO.NET default.</summary>
    public virtual int? CommandTimeout => null;

    /// <summary>
    /// A new value for a client-generated <see cref="Guid"/> key that is still empty when the entity is inserted (MAP-10).
    /// The default is a version 7 Guid (<see cref="Guid.CreateVersion7()"/>), whose bytes sort in generation order when
    /// compared one by one, as PostgreSQL compares <c>uuid</c>. A provider whose database compares Guids differently
    /// returns values that sort in generation order there (SQL Server). Called once per generated key, on any thread.
    /// </summary>
    public virtual Guid GenerateGuidKey() => Guid.CreateVersion7();

    /// <summary>The maximum number of statements batched in one command (WRT-2).</summary>
    public virtual int MaxBatchSize => 42;

    public abstract TypeMappingSource TypeMappings { get; }

    /// <summary>Creates a SQL generator; generators are stateful, so a new one is created per rendering.</summary>
    public abstract QuerySqlGenerator CreateQuerySqlGenerator();

    public abstract UpdateSqlGenerator UpdateSqlGenerator { get; }

    public virtual IReadOnlyList<IMethodCallTranslator> MethodTranslators => [];

    public virtual IReadOnlyList<IMemberTranslator> MemberTranslators => [];

    public virtual SqlExpressionFactory SqlExpressionFactory => _sqlExpressionFactory ??= new SqlExpressionFactory(TypeMappings);

    /// <summary>Provider post-processing of a translated tree (e.g. SQL Server boolean search conditions).</summary>
    public virtual SqlExpression PostProcess(SqlExpression expression) => expression;

    /// <summary>Quotes an identifier.</summary>
    public abstract string DelimitIdentifier(string identifier);

    /// <summary>
    /// How the database compares delimited identifiers, e.g. to find two properties mapped to the same column. The default
    /// ignores case (SQL Server with its default collations); a database whose quoted identifiers are case-sensitive
    /// (PostgreSQL) returns <see cref="StringComparer.Ordinal"/>.
    /// </summary>
    public virtual StringComparer IdentifierComparer => StringComparer.OrdinalIgnoreCase;

    /// <summary>The default schema of the database, if the provider has one.</summary>
    public virtual string? DefaultSchema => null;

    /// <summary>The column holding a database-generated row version when the provider uses a system column (PostgreSQL <c>xmin</c>).</summary>
    public virtual string? RowVersionColumnName => null;

    /// <summary>
    /// The part of this provider's configuration that affects the model, translation and SQL generation. Contexts whose
    /// options have equal keys share one model and plan cache (ARCHITECTURE.md §5). Connection settings are not part of it.
    /// </summary>
    public virtual object ServiceCacheKey => GetType();

    /// <summary>Adds provider-specific model errors (e.g. unsupported row version types) to <paramref name="errors"/>.</summary>
    public virtual void ValidateModel(IModel model, ICollection<string> errors)
    {
    }

    /// <summary>
    /// Whether <paramref name="connection"/>, opened inside an ambient <see cref="System.Transactions.TransactionScope"/>,
    /// enlisted in it automatically: the <c>Enlist</c> connection-string keyword, true unless set to false (TX-5). A
    /// multi-statement write on a connection that did not enlist starts its own local transaction (TX-1).
    /// </summary>
    public virtual bool EnlistsInAmbientTransaction(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var builder = new DbConnectionStringBuilder { ConnectionString = connection.ConnectionString };
        return !builder.TryGetValue("Enlist", out var value)
               || Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.Trim().ToUpperInvariant() is not ("FALSE" or "NO" or "0");
    }

    /// <summary>
    /// Whether savepoint statements can be sent in the same command as a write. A single-row write inside a transaction
    /// is protected by a savepoint, so a failure undoes only that write (TX-1); with this enabled the savepoint costs no
    /// extra round trip. When <see langword="false"/> (the default), EF Micro calls <see cref="DbTransaction.SaveAsync"/>
    /// before the write instead. When <see langword="true"/>, writes on a connection enlisted in an ambient
    /// <see cref="System.Transactions.TransactionScope"/> are protected the same way (and a range with separate savepoint
    /// statements, see <see cref="SupportsSavepointsInAmbientTransaction"/>), so the enlisted connection's commands must
    /// run in a database transaction where savepoints work.
    /// </summary>
    public virtual bool SupportsSavepointStatements => false;

    /// <summary>
    /// Whether <c>InsertRangeAsync</c> on a connection enlisted in an ambient
    /// <see cref="System.Transactions.TransactionScope"/> is protected by a savepoint sent as statements
    /// (<see cref="CreateSavepointSql"/>, <see cref="RollbackToSavepointSql"/>, <see cref="ReleaseSavepointSql"/>), so a
    /// failed range leaves none of its rows in the scope's transaction and the transaction stays usable. Defaults to
    /// <see cref="SupportsSavepointStatements"/>; SQL Server overrides it (<c>SAVE TRANSACTION</c>, unless distributed
    /// transactions are enabled: a transaction with a savepoint cannot be promoted). When <see langword="false"/>, or when
    /// the savepoint statement fails (SQL Server allows no savepoint in a distributed transaction), a failed range rolls
    /// the scope's transaction back instead, so completing the scope throws.
    /// </summary>
    public virtual bool SupportsSavepointsInAmbientTransaction => SupportsSavepointStatements;

    /// <summary>
    /// Whether a command on a connection with a local transaction must be given that transaction, or fails before it is
    /// sent (SqlClient: "… requires the command to have a transaction …"). When <see langword="true"/>, an
    /// <see cref="InvalidOperationException"/> from a command on the user-supplied connection, outside any transaction
    /// EF Micro knows about, is reported as a transaction that was not passed to <c>UseTransaction</c> (TX-4), with the
    /// provider's exception as the inner exception. The default is <see langword="false"/>: the provider runs such
    /// commands in the connection's transaction (Npgsql).
    /// </summary>
    public virtual bool RequiresTransactionOnCommands => false;

    /// <summary>The statement, ending with <c>;</c>, that creates a savepoint (used with <see cref="SupportsSavepointStatements"/>).</summary>
    public virtual string CreateSavepointSql(string name) => "SAVEPOINT " + DelimitIdentifier(name) + ";";

    /// <summary>
    /// The statement, ending with <c>;</c>, that releases a savepoint (used with <see cref="SupportsSavepointStatements"/>
    /// and <see cref="SupportsSavepointsInAmbientTransaction"/>), or an empty string when the database has none and keeps
    /// savepoints until the transaction ends (SQL Server).
    /// </summary>
    public virtual string ReleaseSavepointSql(string name) => "RELEASE SAVEPOINT " + DelimitIdentifier(name) + ";";

    /// <summary>The statement, ending with <c>;</c>, that rolls back to a savepoint (used with <see cref="SupportsSavepointStatements"/>).</summary>
    public virtual string RollbackToSavepointSql(string name) => "ROLLBACK TO SAVEPOINT " + DelimitIdentifier(name) + ";";

    /// <summary>
    /// Whether the database transaction <paramref name="connection"/> runs in was aborted, so it can only be rolled back
    /// (PostgreSQL after a failed statement), or was already rolled back by the database (SQL Server after some errors,
    /// e.g. a failed conversion or any error under <c>XACT_ABORT ON</c>). EF Micro asks after an operation on a
    /// connection enlisted in an ambient <see cref="System.Transactions.TransactionScope"/> failed, because it does not
    /// run that transaction's commit: an aborted transaction then rolls the scope back, so completing it throws instead of
    /// silently committing nothing, and later operations in the scope fail instead of running without a transaction.
    /// The default returns <see langword="false"/>: a failed statement does not abort the transaction.
    /// </summary>
    public virtual bool IsTransactionAborted(DbConnection connection) => false;

    /// <inheritdoc cref="IsTransactionAborted"/>
    public virtual ValueTask<bool> IsTransactionAbortedAsync(DbConnection connection, CancellationToken cancellationToken)
        => new(IsTransactionAborted(connection));

    /// <summary>
    /// Commits a transaction started with <c>BeginTransactionAsync</c> or passed to <c>UseTransaction</c> (TX-2). A
    /// provider whose database can end a transaction without committing it, and without an error, must detect that here
    /// and throw: PostgreSQL answers <c>COMMIT</c> with <c>ROLLBACK</c> after a statement in the transaction failed.
    /// </summary>
    /// <param name="transaction">The transaction to commit.</param>
    /// <param name="mayBeAborted">
    /// <see langword="false"/> when every command EF Micro ran in the transaction succeeded (or a savepoint undid its
    /// failure) and no other code could use the transaction: no user-supplied connection, no <c>UseTransaction</c>, no
    /// command interceptors, and <c>MicroTransaction.DbTransaction</c> was never read. The transaction cannot have been
    /// aborted then, and a provider that checks before committing can skip the check.
    /// </param>
    /// <param name="cancellationToken">Cancels the commit.</param>
    public virtual Task CommitTransactionAsync(DbTransaction transaction, bool mayBeAborted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// When <paramref name="exception"/> is a NOT NULL violation, the column it names, or an empty string when the error
    /// does not say which; otherwise <see langword="null"/>. Used to explain inserts that leave out a key EF Micro treats
    /// as generated by the database (W-11).
    /// </summary>
    public virtual string? GetNotNullViolationColumn(DbException exception) => null;

    /// <summary>
    /// Whether <paramref name="exception"/>, thrown by a command whose token is cancelled, can be the way the driver reports
    /// the cancellation; it is then thrown as an <see cref="OperationCanceledException"/> (QRY-5). An error with a cause of
    /// its own, such as a violated constraint or a command timeout, is not. By default that is a <see cref="TimeoutException"/>
    /// inside, and every SQLSTATE except 57014 (<c>query_canceled</c>).
    /// </summary>
    public virtual bool MayBeCancellation(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.SqlState is null or "" or "57014" && exception.InnerException is not TimeoutException;
    }

    /// <summary>
    /// The error code the database returned for a failed command, recorded as the OpenTelemetry <c>error.type</c> and
    /// <c>db.response.status_code</c> of spans and metrics (DIA-2), or <see langword="null"/> when there is none (the
    /// exception type is recorded then). The default is the SQLSTATE (<see cref="DbException.SqlState"/>), as PostgreSQL
    /// reports it; SQL Server returns its error number.
    /// </summary>
    public virtual string? GetErrorCode(DbException exception) => exception.SqlState is { Length: > 0 } state ? state : null;
}

/// <summary>Translates a method call to SQL, or returns <see langword="null"/> when it does not handle it (QRY-4).</summary>
[Experimental("EFMICRO001")]
public interface IMethodCallTranslator
{
    SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, SqlExpressionFactory sqlExpressionFactory);
}

/// <summary>Translates a property or field access to SQL, or returns <see langword="null"/> when it does not handle it (QRY-4).</summary>
[Experimental("EFMICRO001")]
public interface IMemberTranslator
{
    SqlExpression? Translate(SqlExpression? instance, MemberInfo member, Type returnType, SqlExpressionFactory sqlExpressionFactory);
}
