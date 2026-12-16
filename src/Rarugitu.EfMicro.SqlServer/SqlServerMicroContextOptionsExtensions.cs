using System.Data.Common;
using Microsoft.Data.SqlClient;
using Rarugitu.EfMicro.SqlServer;

namespace Rarugitu.EfMicro;

/// <summary>Configures a context to use SQL Server.</summary>
public static class SqlServerMicroContextOptionsExtensions
{
    /// <summary>Uses SQL Server with a connection string. Each operation opens a pooled connection (CTX-4).</summary>
    public static MicroContextOptionsBuilder UseSqlServer(
        this MicroContextOptionsBuilder optionsBuilder,
        string connectionString,
        Action<SqlServerOptionsBuilder>? sqlServerOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return optionsBuilder.UseProvider(Configure(new SqlServerOptionsBuilder { ConnectionString = connectionString }, sqlServerOptionsAction));
    }

    /// <summary>Uses SQL Server with a connection the caller owns. EF Micro opens it if needed but never disposes it.</summary>
    public static MicroContextOptionsBuilder UseSqlServer(
        this MicroContextOptionsBuilder optionsBuilder,
        DbConnection connection,
        Action<SqlServerOptionsBuilder>? sqlServerOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentNullException.ThrowIfNull(connection);
        return optionsBuilder.UseProvider(Configure(new SqlServerOptionsBuilder { Connection = connection }, sqlServerOptionsAction));
    }

    /// <inheritdoc cref="UseSqlServer(MicroContextOptionsBuilder, string, Action{SqlServerOptionsBuilder})"/>
    public static MicroContextOptionsBuilder<TContext> UseSqlServer<TContext>(
        this MicroContextOptionsBuilder<TContext> optionsBuilder,
        string connectionString,
        Action<SqlServerOptionsBuilder>? sqlServerOptionsAction = null)
        where TContext : MicroContext
        => (MicroContextOptionsBuilder<TContext>)UseSqlServer((MicroContextOptionsBuilder)optionsBuilder, connectionString, sqlServerOptionsAction);

    /// <inheritdoc cref="UseSqlServer(MicroContextOptionsBuilder, DbConnection, Action{SqlServerOptionsBuilder})"/>
    public static MicroContextOptionsBuilder<TContext> UseSqlServer<TContext>(
        this MicroContextOptionsBuilder<TContext> optionsBuilder,
        DbConnection connection,
        Action<SqlServerOptionsBuilder>? sqlServerOptionsAction = null)
        where TContext : MicroContext
        => (MicroContextOptionsBuilder<TContext>)UseSqlServer((MicroContextOptionsBuilder)optionsBuilder, connection, sqlServerOptionsAction);

    private static SqlServerDatabaseProvider Configure(SqlServerOptionsBuilder builder, Action<SqlServerOptionsBuilder>? action)
    {
        action?.Invoke(builder);
        return new SqlServerDatabaseProvider(builder);
    }
}

/// <summary>SQL Server specific options.</summary>
public sealed class SqlServerOptionsBuilder
{
    internal SqlServerOptionsBuilder()
    {
    }

    internal string? ConnectionString { get; init; }

    internal DbConnection? Connection { get; init; }

    internal int? Timeout { get; private set; }

    internal int BatchSize { get; private set; } = 42;

    /// <summary>The command timeout in seconds.</summary>
    public SqlServerOptionsBuilder CommandTimeout(int? commandTimeout)
    {
        if (commandTimeout is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(commandTimeout), "The command timeout cannot be negative.");
        }

        Timeout = commandTimeout;
        return this;
    }

    /// <summary>The maximum number of statements in one batch for InsertRangeAsync (WRT-2). Default 42.</summary>
    public SqlServerOptionsBuilder MaxBatchSize(int maxBatchSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatchSize, 1);
        BatchSize = maxBatchSize;
        return this;
    }

    internal SqlConnection CreateConnection() => new(ConnectionString);
}
