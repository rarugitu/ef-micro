using System.Data.Common;
using Npgsql;
using Rarugitu.EfMicro.PostgreSql;

namespace Rarugitu.EfMicro;

/// <summary>Configures a context to use PostgreSQL (Npgsql).</summary>
public static class NpgsqlMicroContextOptionsExtensions
{
    /// <summary>Uses PostgreSQL with a connection string. Connections come from Npgsql's pool for that string.</summary>
    public static MicroContextOptionsBuilder UseNpgsql(
        this MicroContextOptionsBuilder optionsBuilder,
        string connectionString,
        Action<NpgsqlOptionsBuilder>? npgsqlOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return optionsBuilder.UseProvider(Configure(new NpgsqlOptionsBuilder { ConnectionString = connectionString }, npgsqlOptionsAction));
    }

    /// <summary>Uses PostgreSQL with an <see cref="NpgsqlDataSource"/> (recommended; register it as a singleton).</summary>
    public static MicroContextOptionsBuilder UseNpgsql(
        this MicroContextOptionsBuilder optionsBuilder,
        NpgsqlDataSource dataSource,
        Action<NpgsqlOptionsBuilder>? npgsqlOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentNullException.ThrowIfNull(dataSource);
        return optionsBuilder.UseProvider(Configure(new NpgsqlOptionsBuilder { DataSource = dataSource }, npgsqlOptionsAction));
    }

    /// <summary>Uses PostgreSQL with a connection the caller owns. EF Micro opens it if needed but never disposes it.</summary>
    public static MicroContextOptionsBuilder UseNpgsql(
        this MicroContextOptionsBuilder optionsBuilder,
        DbConnection connection,
        Action<NpgsqlOptionsBuilder>? npgsqlOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentNullException.ThrowIfNull(connection);
        return optionsBuilder.UseProvider(Configure(new NpgsqlOptionsBuilder { Connection = connection }, npgsqlOptionsAction));
    }

    /// <inheritdoc cref="UseNpgsql(MicroContextOptionsBuilder, string, Action{NpgsqlOptionsBuilder})"/>
    public static MicroContextOptionsBuilder<TContext> UseNpgsql<TContext>(
        this MicroContextOptionsBuilder<TContext> optionsBuilder,
        string connectionString,
        Action<NpgsqlOptionsBuilder>? npgsqlOptionsAction = null)
        where TContext : MicroContext
        => (MicroContextOptionsBuilder<TContext>)UseNpgsql((MicroContextOptionsBuilder)optionsBuilder, connectionString, npgsqlOptionsAction);

    /// <inheritdoc cref="UseNpgsql(MicroContextOptionsBuilder, NpgsqlDataSource, Action{NpgsqlOptionsBuilder})"/>
    public static MicroContextOptionsBuilder<TContext> UseNpgsql<TContext>(
        this MicroContextOptionsBuilder<TContext> optionsBuilder,
        NpgsqlDataSource dataSource,
        Action<NpgsqlOptionsBuilder>? npgsqlOptionsAction = null)
        where TContext : MicroContext
        => (MicroContextOptionsBuilder<TContext>)UseNpgsql((MicroContextOptionsBuilder)optionsBuilder, dataSource, npgsqlOptionsAction);

    /// <inheritdoc cref="UseNpgsql(MicroContextOptionsBuilder, DbConnection, Action{NpgsqlOptionsBuilder})"/>
    public static MicroContextOptionsBuilder<TContext> UseNpgsql<TContext>(
        this MicroContextOptionsBuilder<TContext> optionsBuilder,
        DbConnection connection,
        Action<NpgsqlOptionsBuilder>? npgsqlOptionsAction = null)
        where TContext : MicroContext
        => (MicroContextOptionsBuilder<TContext>)UseNpgsql((MicroContextOptionsBuilder)optionsBuilder, connection, npgsqlOptionsAction);

    private static NpgsqlDatabaseProvider Configure(NpgsqlOptionsBuilder builder, Action<NpgsqlOptionsBuilder>? action)
    {
        action?.Invoke(builder);
        return new NpgsqlDatabaseProvider(builder);
    }
}

/// <summary>PostgreSQL specific options.</summary>
public sealed class NpgsqlOptionsBuilder
{
    internal NpgsqlOptionsBuilder()
    {
    }

    internal string? ConnectionString { get; init; }

    internal NpgsqlDataSource? DataSource { get; init; }

    internal DbConnection? Connection { get; init; }

    internal int? Timeout { get; private set; }

    internal int BatchSize { get; private set; } = 42;

    /// <summary>The command timeout in seconds.</summary>
    public NpgsqlOptionsBuilder CommandTimeout(int? commandTimeout)
    {
        if (commandTimeout is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(commandTimeout), "The command timeout cannot be negative.");
        }

        Timeout = commandTimeout;
        return this;
    }

    /// <summary>The maximum number of statements in one batch for InsertRangeAsync (WRT-2). Default 42.</summary>
    public NpgsqlOptionsBuilder MaxBatchSize(int maxBatchSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatchSize, 1);
        BatchSize = maxBatchSize;
        return this;
    }
}
