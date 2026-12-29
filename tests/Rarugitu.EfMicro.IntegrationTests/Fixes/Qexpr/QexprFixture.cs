using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Npgsql;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Testcontainers.PostgreSql;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>A database with the qexpr tables and <see cref="QexprSeed"/>, shared by the qexpr tests of one provider.</summary>
public abstract class QexprFixture : IAsyncLifetime
{
    public abstract ProviderKind Provider { get; }

    public bool IsSqlServer => Provider == ProviderKind.SqlServer;

    public abstract QexprContext CreateContext();

    public abstract ValueTask InitializeAsync();

    public abstract ValueTask DisposeAsync();

    protected async Task CreateSchemaAsync(DbConnection connection)
    {
        var script = IsSqlServer ? SqlServerSchema : PostgreSqlSchema;
        foreach (var statement in script.Split(";\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Concat(SeedStatements()))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
    }

    private IEnumerable<string> SeedStatements()
    {
        foreach (var n in QexprSeed.Nums)
        {
            object?[] values =
            [
                n.Id, n.I, n.J, n.K, n.N, n.Dec, n.Dbl, n.Name, n.Note, n.Active, n.P, n.Q, (int)n.Tier, (int?)n.OptTier, n.TextTier.ToString(),
                (int)n.Flags, n.Day, n.At, n.MaybeAt, n.Span, (int)n.B, (int?)n.OptB, (int)n.SB, (int)n.US, n.Grade.ToString(), n.G, n.Opt?.W, n.Opt?.H,
                (int?)n.OptS, n.OptF,
            ];
            yield return $"INSERT INTO {Q("QxNums")} VALUES ({string.Join(", ", values.Select(Literal))})";
        }

        foreach (var d in QexprSeed.Docs)
        {
            yield return $"INSERT INTO {Q("QxDocs")} VALUES ({Literal(d.Id)}, {Literal(d.Title)}, {Literal(d.IsDeleted)})";
        }

        foreach (var r in QexprSeed.DocRefs)
        {
            yield return $"INSERT INTO {Q("QxDocRefs")} VALUES ({Literal(r.Id)}, {Literal(r.DocId)}, {Literal(r.NumId)})";
        }

        foreach (var c in CastSeed.Rows)
        {
            object?[] values =
            [
                c.Id, (int)c.State, (int?)c.OptState, c.TextState.ToString(), c.OptTextState?.ToString(), (long)c.LongState, (int)c.CastState, (int)c.Level, (int?)c.OptLevel,
                (int)c.Shift, (long)c.Big, (int)c.Marks, c.Rank, c.OptRank, (int)c.SmallRank, c.Paid, c.M, c.Flag, c.NumFlag is { } flag ? flag ? 1 : 0 : null, c.OptDec, c.OptGuid, c.Note,
            ];
            yield return $"INSERT INTO {Q("QxCasts")} VALUES ({string.Join(", ", values.Select(Literal))})";
        }

        foreach (var i in CastSeed.Items)
        {
            yield return $"INSERT INTO {Q("QxCastItems")} VALUES ({i.Id}, {i.CastId}, {(int)i.Level})";
        }
    }

    private string Q(string name) => IsSqlServer ? $"[{name}]" : $"\"{name}\"";

    private string Literal(object? value)
        => value switch
        {
            null => "NULL",
            bool b => IsSqlServer ? (b ? "1" : "0") : (b ? "TRUE" : "FALSE"),
            string s => (IsSqlServer ? "N'" : "'") + s.Replace("'", "''", StringComparison.Ordinal) + "'",
            DateOnly d => "'" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "'",
            DateTime t => "'" + t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + (IsSqlServer ? "'" : "+00'"),
            TimeSpan t => "'" + t.ToString("c", CultureInfo.InvariantCulture) + "'",
            Guid g => "'" + g + "'",
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException(value.GetType().Name),
        };

    private const string PostgreSqlSchema = """
        CREATE TABLE "QxNums" (
            "Id" integer PRIMARY KEY, "I" integer NOT NULL, "J" integer NOT NULL, "K" integer NOT NULL, "N" integer NULL,
            "Dec" numeric(18,4) NOT NULL, "Dbl" double precision NOT NULL, "Name" text NOT NULL, "Note" text NULL,
            "Active" boolean NOT NULL, "P" boolean NULL, "Q" boolean NULL, "Tier" integer NOT NULL, "OptTier" integer NULL,
            "TextTier" character varying(20) NOT NULL, "Flags" integer NOT NULL, "Day" date NULL, "At" timestamp with time zone NOT NULL,
            "MaybeAt" timestamp with time zone NULL, "Span" interval NOT NULL, "B" smallint NOT NULL, "OptB" smallint NULL,
            "SB" smallint NOT NULL, "US" integer NOT NULL, "Grade" character varying(1) NOT NULL, "G" uuid NULL,
            "Opt_W" integer NULL, "Opt_H" integer NULL, "OptS" smallint NULL, "OptF" real NULL);
        CREATE TABLE "QxDocs" ("Id" integer PRIMARY KEY, "Title" text NOT NULL, "IsDeleted" boolean NOT NULL);
        CREATE TABLE "QxDocRefs" ("Id" integer PRIMARY KEY, "DocId" integer NOT NULL REFERENCES "QxDocs" ("Id"), "NumId" integer NOT NULL REFERENCES "QxNums" ("Id"));
        CREATE TABLE "QxCasts" (
            "Id" integer PRIMARY KEY, "State" integer NOT NULL, "OptState" integer NULL, "TextState" character varying(20) NOT NULL,
            "OptTextState" character varying(20) NULL, "LongState" bigint NOT NULL, "CastState" smallint NOT NULL, "Level" smallint NOT NULL,
            "OptLevel" smallint NULL, "Shift" smallint NOT NULL, "Big" bigint NOT NULL, "Marks" smallint NOT NULL, "Rank" integer NOT NULL,
            "OptRank" integer NULL, "SmallRank" smallint NOT NULL, "Paid" integer NOT NULL, "M" integer NULL, "Flag" boolean NULL,
            "NumFlag" integer NULL, "OptDec" numeric(18,4) NULL, "OptGuid" uuid NULL, "Note" text NULL);
        CREATE TABLE "QxCastItems" ("Id" integer PRIMARY KEY, "CastId" integer NOT NULL REFERENCES "QxCasts" ("Id") ON DELETE CASCADE, "Level" smallint NOT NULL)
        """;

    private const string SqlServerSchema = """
        CREATE TABLE [QxNums] (
            [Id] int PRIMARY KEY, [I] int NOT NULL, [J] int NOT NULL, [K] int NOT NULL, [N] int NULL,
            [Dec] decimal(18,4) NOT NULL, [Dbl] float NOT NULL, [Name] nvarchar(max) NOT NULL, [Note] nvarchar(max) NULL,
            [Active] bit NOT NULL, [P] bit NULL, [Q] bit NULL, [Tier] int NOT NULL, [OptTier] int NULL,
            [TextTier] nvarchar(20) NOT NULL, [Flags] int NOT NULL, [Day] date NULL, [At] datetime2 NOT NULL,
            [MaybeAt] datetime2 NULL, [Span] time NOT NULL, [B] tinyint NOT NULL, [OptB] tinyint NULL,
            [SB] smallint NOT NULL, [US] int NOT NULL, [Grade] nvarchar(1) NOT NULL, [G] uniqueidentifier NULL,
            [Opt_W] int NULL, [Opt_H] int NULL, [OptS] smallint NULL, [OptF] real NULL);
        CREATE TABLE [QxDocs] ([Id] int PRIMARY KEY, [Title] nvarchar(max) NOT NULL, [IsDeleted] bit NOT NULL);
        CREATE TABLE [QxDocRefs] ([Id] int PRIMARY KEY, [DocId] int NOT NULL REFERENCES [QxDocs] ([Id]), [NumId] int NOT NULL REFERENCES [QxNums] ([Id]));
        CREATE TABLE [QxCasts] (
            [Id] int PRIMARY KEY, [State] int NOT NULL, [OptState] int NULL, [TextState] nvarchar(20) NOT NULL,
            [OptTextState] nvarchar(20) NULL, [LongState] bigint NOT NULL, [CastState] smallint NOT NULL, [Level] tinyint NOT NULL,
            [OptLevel] tinyint NULL, [Shift] smallint NOT NULL, [Big] bigint NOT NULL, [Marks] tinyint NOT NULL, [Rank] int NOT NULL,
            [OptRank] int NULL, [SmallRank] tinyint NOT NULL, [Paid] int NOT NULL, [M] int NULL, [Flag] bit NULL,
            [NumFlag] int NULL, [OptDec] decimal(18,4) NULL, [OptGuid] uniqueidentifier NULL, [Note] nvarchar(max) NULL);
        CREATE TABLE [QxCastItems] ([Id] int PRIMARY KEY, [CastId] int NOT NULL REFERENCES [QxCasts] ([Id]) ON DELETE CASCADE, [Level] tinyint NOT NULL)
        """;
}

public sealed class QexprPostgreSqlFixture : QexprFixture
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Environment.GetEnvironmentVariable("EFMICRO_PG_IMAGE") ?? "postgres:15").Build();
    private NpgsqlDataSource? _dataSource;

    public override ProviderKind Provider => ProviderKind.PostgreSql;

    public override async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _dataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        await using var connection = await _dataSource.OpenConnectionAsync();
        await CreateSchemaAsync(connection);
    }

    public override QexprContext CreateContext() => new(new MicroContextOptionsBuilder<QexprContext>().UseNpgsql(_dataSource!).Options);

    public override async ValueTask DisposeAsync()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }

        await _container.DisposeAsync();
    }
}

/// <summary>SQL Server, only when <c>EFMICRO_SQLSERVER=1</c> or <c>EFMICRO_SQLSERVER_CONNECTION</c>; otherwise the tests are skipped.</summary>
public sealed class QexprSqlServerFixture : QexprFixture
{
    private SqlServerTestDatabase? _database;
    private string? _connectionString;

    public override ProviderKind Provider => ProviderKind.SqlServer;

    public override async ValueTask InitializeAsync()
    {
        if (!SqlServerFixture.IsEnabled)
        {
            return;
        }

        _database = await SqlServerTestDatabase.CreateAsync("EfMicroQexpr");
        _connectionString = _database.ConnectionString;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await CreateSchemaAsync(connection);
    }

    public override QexprContext CreateContext()
    {
        Assert.SkipUnless(SqlServerFixture.IsEnabled, SqlServerFixture.SkipReason);
        return new(new MicroContextOptionsBuilder<QexprContext>().UseSqlServer(_connectionString!).Options);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class QexprPostgreSqlCollection : ICollectionFixture<QexprPostgreSqlFixture>
{
    public const string Name = "Qexpr.PostgreSql";
}

[CollectionDefinition(Name)]
public sealed class QexprSqlServerCollection : ICollectionFixture<QexprSqlServerFixture>
{
    public const string Name = "Qexpr.SqlServer";
}

/// <summary>Base of the qexpr tests: one database per provider, results compared with LINQ to Objects.</summary>
public abstract class QexprTestBase(QexprFixture fixture)
{
    protected QexprFixture Fixture { get; } = fixture;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected static IQueryable<QxNum> ExpectedNums => QexprSeed.Nums.AsQueryable();

    protected QexprContext Db() => Fixture.CreateContext();
}
