using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.SqlClient;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Providers;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.SqlServer.Query;
using Rarugitu.EfMicro.SqlServer.Storage;
using Rarugitu.EfMicro.SqlServer.Update;
using Rarugitu.EfMicro.Storage;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.SqlServer;

/// <summary>The SQL Server provider (Microsoft.Data.SqlClient).</summary>
[Experimental("EFMICRO001")]
public sealed class SqlServerDatabaseProvider : DatabaseProvider
{
    private readonly SqlServerOptionsBuilder _options;
    private SqlExpressionFactory? _sqlExpressionFactory;

    internal SqlServerDatabaseProvider(SqlServerOptionsBuilder options) => _options = options;

    /// <summary>A provider without connection details, for model building and SQL generation (tests, tooling).</summary>
    public SqlServerDatabaseProvider()
        : this(new SqlServerOptionsBuilder())
    {
    }

    public override string Name => "SqlServer";

    public override int MaxParameterCount => 2100;

    public override bool SupportsBooleanPredicatesInProjection => false;

    public override bool SupportsSubqueriesInAggregates => false;

    public override DbConnection? Connection => _options.Connection;

    public override int? CommandTimeout => _options.Timeout;

    public override int MaxBatchSize => _options.BatchSize;

    /// <summary>
    /// A Guid that sorts in generation order the way SQL Server compares <c>uniqueidentifier</c>
    /// (<see cref="SqlServerSequentialGuid"/>), so new keys go to the end of a clustered index; a version 7 Guid with
    /// <see cref="SqlServerOptionsBuilder.UseVersion7GuidKeys"/>.
    /// </summary>
    public override Guid GenerateGuidKey() => _options.Version7GuidKeys ? Guid.CreateVersion7() : SqlServerSequentialGuid.Next();

    public override TypeMappingSource TypeMappings => SqlServerTypeMappingSource.Instance;

    public override UpdateSqlGenerator UpdateSqlGenerator { get; } = new SqlServerUpdateSqlGenerator();

    public override string? DefaultSchema => null;

    public override DbConnection CreateConnection()
        => _options.ConnectionString is null
            ? throw new InvalidOperationException("EF Micro: no SQL Server connection string or connection was configured. Call UseSqlServer(connectionString).")
            : _options.CreateConnection();

    public override QuerySqlGenerator CreateQuerySqlGenerator() => new SqlServerQuerySqlGenerator();

    public override SqlExpressionFactory SqlExpressionFactory => _sqlExpressionFactory ??= new SqlServerSqlExpressionFactory(TypeMappings);

    public override IReadOnlyList<IMethodCallTranslator> MethodTranslators { get; } = [SqlServerTranslators.Instance];

    public override IReadOnlyList<IMemberTranslator> MemberTranslators { get; } = [SqlServerTranslators.Instance];

    public override SqlExpression PostProcess(SqlExpression expression)
        => expression is SelectExpression ? new SearchConditionConverter(SqlExpressionFactory).Visit(expression)! : expression;

    public override string DelimitIdentifier(string identifier) => SqlServerQuerySqlGenerator.Bracket(identifier);

    public override bool EnlistsInAmbientTransaction(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return new SqlConnectionStringBuilder(connection.ConnectionString).Enlist;
    }

    /// <summary>SqlClient rejects a command without the transaction its connection has.</summary>
    public override bool RequiresTransactionOnCommands => true;

    /// <summary>
    /// <c>InsertRangeAsync</c> on a connection enlisted in a <see cref="System.Transactions.TransactionScope"/> runs
    /// <c>SAVE TRANSACTION</c> first: SQL Server keeps running the statements of a batch after one fails, and keeps the
    /// earlier batches, so without a savepoint a failed range would leave some of its rows in the scope's transaction. A
    /// single-row write needs none (a failed statement is undone on its own and does not abort the transaction).
    /// SQL Server cannot promote a transaction with a savepoint to a distributed one (error 3933), and T-SQL cannot
    /// release a savepoint, so when the application allows distributed transactions
    /// (<see cref="System.Transactions.TransactionManager.ImplicitDistributedTransactions"/>, Windows only, off by
    /// default) no savepoint is made: a failed range then rolls the scope's transaction back instead.
    /// </summary>
    public override bool SupportsSavepointsInAmbientTransaction => !System.Transactions.TransactionManager.ImplicitDistributedTransactions;

    public override string CreateSavepointSql(string name) => "SAVE TRANSACTION " + DelimitIdentifier(name) + ";";

    /// <summary>T-SQL has no statement to release a savepoint; savepoints end with the transaction.</summary>
    public override string ReleaseSavepointSql(string name) => string.Empty;

    public override string RollbackToSavepointSql(string name) => "ROLLBACK TRANSACTION " + DelimitIdentifier(name) + ";";

    /// <summary>
    /// <c>XACT_STATE()</c> is 1 in a committable transaction; 0 after SQL Server rolled the transaction back (a failed
    /// conversion, a deadlock, any error under <c>XACT_ABORT ON</c>), when later commands on the connection would run
    /// without a transaction; -1 when the transaction can only be rolled back.
    /// </summary>
    public override bool IsTransactionAborted(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var probe = connection.CreateCommand();
        probe.CommandText = TransactionStateSql;
        return Convert.ToInt32(probe.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 1;
    }

    /// <inheritdoc cref="IsTransactionAborted"/>
    public override async ValueTask<bool> IsTransactionAbortedAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await using var probe = connection.CreateCommand();
        probe.CommandText = TransactionStateSql;
        return Convert.ToInt32(await probe.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) != 1;
    }

    private const string TransactionStateSql = "SELECT XACT_STATE();";

    /// <summary>
    /// The SQL Server error number (<see cref="SqlException.Number"/>, e.g. <c>2627</c>), as the OpenTelemetry database
    /// semantic conventions ask for SQL Server's <c>error.type</c> and <c>db.response.status_code</c> (A-5).
    /// </summary>
    public override string? GetErrorCode(DbException exception)
        => exception is SqlException sqlException
            ? sqlException.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : base.GetErrorCode(exception);

    /// <summary>
    /// Error 515 ("Cannot insert the value NULL into column 'X', table '…'"); the column is read from the message, so it is
    /// empty when the server's language words it differently.
    /// </summary>
    public override string? GetNotNullViolationColumn(DbException exception)
    {
        if (exception is not SqlException { Number: 515 } sqlException)
        {
            return null;
        }

        var message = sqlException.Message;
        var start = message.IndexOf("column '", StringComparison.Ordinal);
        if (start < 0)
        {
            return string.Empty;
        }

        start += "column '".Length;
        var end = message.IndexOf('\'', start);
        return end > start ? message[start..end] : string.Empty;
    }

    public override void ValidateModel(IModel model, ICollection<string> errors)
    {
        foreach (var entityType in model.EntityTypes)
        {
            foreach (var property in entityType.ColumnProperties)
            {
                if (property.IsRowVersion && property.ClrType != typeof(byte[]))
                {
                    errors.Add(
                        $"'{entityType.DisplayName}.{property.Name}' is a row version of type '{property.ClrType.Name}', but SQL Server row versions (rowversion) must be 'byte[]' (CON-1).");
                }

                if (property.Precision > 38 && property.TypeMapping.ProviderClrType == typeof(decimal))
                {
                    errors.Add($"The precision of '{entityType.DisplayName}.{property.Name}' is {property.Precision}; SQL Server decimal columns allow at most 38.");
                }
            }
        }
    }
}
