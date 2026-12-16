using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Data.Common;
using Npgsql;

namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

/// <summary>
/// An in-memory ADO.NET connection whose commands return what the test says, so write paths can be checked without a
/// database (e.g. a driver that reports -1 rows affected, as SqlClient does under <c>SET NOCOUNT ON</c>).
/// </summary>
public sealed class WritesFakeConnection : DbConnection
{
    private ConnectionState _state = ConnectionState.Closed;

    /// <summary>What <c>ExecuteNonQuery</c> returns.</summary>
    public Func<WritesFakeCommand, int> NonQuery { get; set; } = _ => 1;

    /// <summary>What <c>ExecuteScalar</c> returns.</summary>
    public Func<WritesFakeCommand, object?> Scalar { get; set; } = _ => 1;

    /// <summary>What <c>ExecuteReader</c> returns.</summary>
    public Func<WritesFakeCommand, DbDataReader> Reader { get; set; } = _ => new DataTable().CreateDataReader();

    /// <summary>The commands executed, with the method used.</summary>
    public List<(string Method, string CommandText)> Executed { get; } = [];

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string ConnectionString { get; set; } = string.Empty;

    public override string Database => "fake";

    public override string DataSource => "fake";

    public override string ServerVersion => "1.0";

    public override ConnectionState State => _state;

    public override void ChangeDatabase(string databaseName)
    {
    }

    public override void Close() => _state = ConnectionState.Closed;

    public override void Open() => _state = ConnectionState.Open;

    public override Task OpenAsync(CancellationToken cancellationToken)
    {
        _state = ConnectionState.Open;
        return Task.CompletedTask;
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new WritesFakeTransaction(this, isolationLevel);

    protected override DbCommand CreateDbCommand() => new WritesFakeCommand(this);

    /// <summary>A reader with one result set per element, each with one row of the given values.</summary>
    public static DbDataReader Rows(params object?[][] resultSets)
    {
        var set = new DataSet();
        foreach (var values in resultSets)
        {
            var table = new DataTable();
            for (var i = 0; i < values.Length; i++)
            {
                table.Columns.Add("c" + i, values[i]?.GetType() ?? typeof(object));
            }

            table.Rows.Add(values);
            set.Tables.Add(table);
        }

        return set.CreateDataReader();
    }
}

public sealed class WritesFakeTransaction(WritesFakeConnection connection, IsolationLevel isolationLevel) : DbTransaction
{
    public override IsolationLevel IsolationLevel { get; } = isolationLevel;

    protected override DbConnection DbConnection { get; } = connection;

    public override void Commit()
    {
    }

    public override void Rollback()
    {
    }

    public override void Save(string savepointName)
    {
    }

    public override void Rollback(string savepointName)
    {
    }

    public override void Release(string savepointName)
    {
    }
}

public sealed class WritesFakeCommand(WritesFakeConnection connection) : DbCommand
{
    // NpgsqlCommand provides a ready DbParameterCollection; its parameters are plain NpgsqlParameters.
    private readonly NpgsqlCommand _parameters = new();

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string CommandText { get; set; } = string.Empty;

    public override int CommandTimeout { get; set; } = 30;

    public override CommandType CommandType { get; set; } = CommandType.Text;

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection { get; set; } = connection;

    protected override DbParameterCollection DbParameterCollection => _parameters.Parameters;

    protected override DbTransaction? DbTransaction { get; set; }

    public override void Cancel()
    {
    }

    public override int ExecuteNonQuery()
    {
        connection.Executed.Add(("NonQuery", CommandText));
        return connection.NonQuery(this);
    }

    public override object? ExecuteScalar()
    {
        connection.Executed.Add(("Scalar", CommandText));
        return connection.Scalar(this);
    }

    public override void Prepare()
    {
    }

    protected override DbParameter CreateDbParameter() => new NpgsqlParameter();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        connection.Executed.Add(("Reader", CommandText));
        return connection.Reader(this);
    }
}

public class WritesUnitVersioned
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    [ConcurrencyCheck]
    public int Version { get; set; }
}

public class WritesUnitPlain
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}

public sealed class WritesUnitContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<WritesUnitVersioned> Versioned { get; set; } = null!;

    public MicroSet<WritesUnitPlain> Plain { get; set; } = null!;

    public static WritesUnitContext Create(WritesFakeConnection connection, bool sqlServer, bool sensitive = false)
    {
        var builder = new MicroContextOptionsBuilder();
        if (sqlServer)
        {
            builder.UseSqlServer(connection);
        }
        else
        {
            builder.UseNpgsql(connection);
        }

        if (sensitive)
        {
            builder.EnableSensitiveDataLogging();
        }

        return new WritesUnitContext(builder.Options);
    }
}
