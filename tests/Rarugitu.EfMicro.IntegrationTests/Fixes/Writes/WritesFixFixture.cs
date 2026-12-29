using System.Data.Common;
using Microsoft.Data.SqlClient;
using Npgsql;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Testcontainers.PostgreSql;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>
/// A database with the tables of the "writes" fix area (WritesFixDomain.cs), shared by every test class of
/// one provider. Tests mark their rows with unique names or batches.
/// </summary>
public abstract class WritesFixFixture : IAsyncLifetime
{
    public abstract ProviderKind Provider { get; }

    public bool IsSqlServer => Provider == ProviderKind.SqlServer;

    public abstract ValueTask InitializeAsync();

    public abstract ValueTask DisposeAsync();

    public abstract MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        where TContext : MicroContext;

    public abstract MicroContextOptionsBuilder<TContext> UseConnection<TContext>(MicroContextOptionsBuilder<TContext> builder, DbConnection connection)
        where TContext : MicroContext;

    /// <summary>A new, closed ADO.NET connection to the test database.</summary>
    public abstract DbConnection CreateConnection();

    public WfxContext Context(Action<MicroContextOptionsBuilder<WfxContext>>? configure = null)
    {
        EnsureAvailable();
        var builder = UseProvider(new MicroContextOptionsBuilder<WfxContext>());
        configure?.Invoke(builder);
        return new WfxContext(builder.Options);
    }

    public WfxFilteredContext Filtered(Action<MicroContextOptionsBuilder<WfxFilteredContext>>? configure = null)
    {
        EnsureAvailable();
        var builder = UseProvider(new MicroContextOptionsBuilder<WfxFilteredContext>());
        configure?.Invoke(builder);
        return new WfxFilteredContext(builder.Options);
    }

    /// <summary>A context on a connection the caller owns (e.g. one with <c>SET NOCOUNT ON</c>).</summary>
    public WfxContext Context(DbConnection connection, Action<MicroContextOptionsBuilder<WfxContext>>? configure = null)
    {
        EnsureAvailable();
        var builder = UseConnection(new MicroContextOptionsBuilder<WfxContext>(), connection);
        configure?.Invoke(builder);
        return new WfxContext(builder.Options);
    }

    /// <summary>Quotes an identifier for raw SQL.</summary>
    public string Q(string identifier) => IsSqlServer ? $"[{identifier}]" : $"\"{identifier}\"";

    public string Bool(bool value) => IsSqlServer ? (value ? "1" : "0") : (value ? "TRUE" : "FALSE");

    public async Task<object?> ScalarAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is DBNull ? null : value;
    }

    public async Task<long> CountAsync(string sql, CancellationToken cancellationToken)
        => Convert.ToInt64(await ScalarAsync(sql, cancellationToken), System.Globalization.CultureInfo.InvariantCulture);

    public async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Inserts a row with raw SQL and returns its identity "Id" (arranging data without the library under test).</summary>
    public async Task<int> InsertRawAsync(string table, IReadOnlyDictionary<string, string> literals, CancellationToken cancellationToken)
    {
        var columns = string.Join(", ", literals.Keys.Select(Q));
        var values = string.Join(", ", literals.Values);
        var sql = IsSqlServer
            ? $"INSERT INTO {Q(table)} ({columns}) OUTPUT INSERTED.{Q("Id")} VALUES ({values})"
            : $"INSERT INTO {Q(table)} ({columns}) VALUES ({values}) RETURNING {Q("Id")}";
        return Convert.ToInt32(await ScalarAsync(sql, cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string Lit(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    protected virtual void EnsureAvailable()
    {
    }

    protected static async Task RunScriptAsync(DbConnection connection, string script)
    {
        // Batches end at a line holding only GO (the script's last line is one, with no line break after it).
        foreach (var batch in System.Text.RegularExpressions.Regex.Split(script.Replace("\r\n", "\n"), @"^[ \t]*GO[ \t]*$", System.Text.RegularExpressions.RegexOptions.Multiline))
        {
            if (string.IsNullOrWhiteSpace(batch))
            {
                continue;
            }

            await using var command = connection.CreateCommand();
            command.CommandText = batch;
            await command.ExecuteNonQueryAsync();
        }
    }

    protected const string PostgreSqlSchema = """
        CREATE TABLE "WfxCustomers" (
            "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Name" text NOT NULL,
            "IsBlocked" boolean NOT NULL,
            "IsDeleted" boolean NOT NULL DEFAULT FALSE
        );
        CREATE TABLE "WfxOrders" (
            "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "CustomerId" integer NOT NULL REFERENCES "WfxCustomers" ("Id"),
            "Note" text NULL,
            "Total" integer NOT NULL CHECK ("Total" >= 0),
            "Batch" text NOT NULL
        );
        CREATE TABLE "WfxVersioned" (
            "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Name" text NOT NULL,
            "Note" text NULL,
            "Version" integer NOT NULL
        );
        CREATE TABLE "WfxBigVersioned" (
            "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Name" text NOT NULL,
            "Version" bigint NOT NULL
        );
        CREATE TABLE "WfxTriggered" (
            "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Name" text NOT NULL,
            "Version" integer NOT NULL
        );
        CREATE TABLE "WfxTriggerLog" (
            "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Note" text NOT NULL
        );
        CREATE TABLE "WfxNoIdentity" (
            "Id" integer PRIMARY KEY,
            "Name" text NOT NULL
        );
        CREATE TABLE "WfxClientKeys" (
            "Id" integer PRIMARY KEY,
            "Name" text NOT NULL
        );
        CREATE TABLE "WfxGuidKeys" (
            "Id" uuid PRIMARY KEY,
            "Batch" text NOT NULL,
            "Seq" integer NOT NULL
        );
        CREATE TABLE "WfxKeylessRows" (
            "Value" integer NOT NULL,
            "Name" text NOT NULL
        );
        CREATE TABLE "WfxSlow" (
            "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Name" text NOT NULL
        );

        -- TriggerReadBackTests: triggers that change, skip or remove the written row.
        CREATE TABLE "WfxTouched" (
            "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Name" text NOT NULL,
            "Touched" integer NOT NULL DEFAULT 0
        );
        CREATE TABLE "WfxTouchedClientKeys" (
            "Code" text NOT NULL,
            "Number" integer NOT NULL,
            "Name" text NOT NULL,
            "Touched" integer NOT NULL DEFAULT 0,
            PRIMARY KEY ("Code", "Number")
        );
        CREATE TABLE "WfxTouchedTimes" (
            "Sensor" integer NOT NULL,
            "At" timestamp(3) with time zone NOT NULL,
            "Name" text NOT NULL,
            "Touched" integer NOT NULL DEFAULT 0,
            PRIMARY KEY ("Sensor", "At")
        );
        CREATE TABLE "WfxInsteadOf" (
            "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Name" text NOT NULL
        );
        CREATE FUNCTION wfx_touch() RETURNS trigger AS $$
        BEGIN
            IF NEW."Name" = 'vanish' THEN
                RETURN NULL;
            END IF;
            NEW."Touched" := CASE WHEN TG_OP = 'INSERT' THEN 1 ELSE OLD."Touched" + 1 END;
            RETURN NEW;
        END;
        $$ LANGUAGE plpgsql;
        CREATE TRIGGER wfx_touch BEFORE INSERT OR UPDATE ON "WfxTouched" FOR EACH ROW EXECUTE FUNCTION wfx_touch();
        CREATE TRIGGER wfx_touch BEFORE INSERT OR UPDATE ON "WfxTouchedClientKeys" FOR EACH ROW EXECUTE FUNCTION wfx_touch();
        CREATE TRIGGER wfx_touch BEFORE INSERT OR UPDATE ON "WfxTouchedTimes" FOR EACH ROW EXECUTE FUNCTION wfx_touch();

        -- NullTokenTests: a token that stays NULL until the first update.
        CREATE TABLE "WfxStamped" (
            "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Name" text NOT NULL,
            "ModifiedAt" timestamp with time zone NULL
        );
        CREATE FUNCTION wfx_stamp() RETURNS trigger AS $$
        BEGIN
            NEW."ModifiedAt" := clock_timestamp();
            RETURN NEW;
        END;
        $$ LANGUAGE plpgsql;
        CREATE TRIGGER wfx_stamp BEFORE UPDATE ON "WfxStamped" FOR EACH ROW EXECUTE FUNCTION wfx_stamp();

        -- WriteFilterSubqueryTests, WriteFilterCollectionTests: tables named like generated aliases, also in a schema.
        CREATE SCHEMA wfs;
        CREATE TABLE "Doc" ("Id" integer PRIMARY KEY, "TenantId" integer NULL, "Text" text NOT NULL);
        CREATE TABLE "w" ("Id" integer PRIMARY KEY, "TenantId" integer NULL, "Text" text NOT NULL);
        CREATE TABLE "W" ("Id" integer PRIMARY KEY, "TenantId" integer NULL, "Text" text NOT NULL);
        CREATE TABLE wfs."Doc" ("Id" integer PRIMARY KEY, "TenantId" integer NULL, "Text" text NOT NULL);
        CREATE TABLE wfs."w" ("Id" integer PRIMARY KEY, "TenantId" integer NULL, "Text" text NOT NULL);
        -- FailedWriteTests: a generated value the model cannot read, and errors found at once and at the commit.
        CREATE TABLE "WfxKinds" ("Id" integer PRIMARY KEY, "Name" text NOT NULL UNIQUE, "Kind" text NOT NULL DEFAULT 'Unknown to the model');
        CREATE TABLE "WfxNodes" (
            "Id" integer PRIMARY KEY,
            "ParentId" integer NULL REFERENCES "WfxNodes" ("Id") DEFERRABLE INITIALLY DEFERRED,
            "NextId" integer NULL REFERENCES "WfxNodes" ("Id")
        );
        -- CancelledQueryTests: cross-joined with itself.
        CREATE TABLE "WfxSeeds" ("Id" integer PRIMARY KEY, "Text" text NOT NULL, "ParentId" integer NULL);
        INSERT INTO "WfxSeeds" VALUES (1, 'seed 1', 1), (2, 'seed 2', 1), (3, 'seed 3', 2), (4, 'seed 4', 2), (5, 'seed 5', 3), (6, 'seed 6', 3), (7, 'seed 7', 4), (8, 'seed 8', 4);
        CREATE TABLE "WfcDocs" ("Id" integer PRIMARY KEY, "TenantId" integer NULL, "Text" text NOT NULL);
        CREATE TABLE "WfsMembers" ("Id" integer PRIMARY KEY, "UserId" integer NOT NULL, "TenantId" integer NULL);

        CREATE FUNCTION wfx_slow() RETURNS trigger AS $$
        BEGIN
            IF NEW."Name" = 'slow' THEN
                PERFORM pg_sleep(5);
            END IF;
            RETURN NEW;
        END;
        $$ LANGUAGE plpgsql;
        CREATE TRIGGER wfx_slow BEFORE UPDATE ON "WfxSlow" FOR EACH ROW EXECUTE FUNCTION wfx_slow();

        CREATE FUNCTION wfx_log() RETURNS trigger AS $$
        BEGIN
            INSERT INTO "WfxTriggerLog" ("Note") VALUES (TG_OP);
            RETURN NULL;
        END;
        $$ LANGUAGE plpgsql;
        CREATE TRIGGER wfx_log AFTER UPDATE OR DELETE ON "WfxTriggered" FOR EACH STATEMENT EXECUTE FUNCTION wfx_log();

        -- Rows named 'skip' are silently not inserted (a BEFORE trigger returning NULL).
        CREATE FUNCTION wfx_skip() RETURNS trigger AS $$
        BEGIN
            IF NEW."Name" = 'skip' THEN
                RETURN NULL;
            END IF;
            RETURN NEW;
        END;
        $$ LANGUAGE plpgsql;
        CREATE TRIGGER wfx_skip BEFORE INSERT ON "WfxClientKeys" FOR EACH ROW EXECUTE FUNCTION wfx_skip();
        CREATE TRIGGER wfx_skip BEFORE INSERT ON "WfxInsteadOf" FOR EACH ROW EXECUTE FUNCTION wfx_skip();
        """;

    protected const string SqlServerSchema = """
        CREATE TABLE [WfxCustomers] (
            [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
            [Name] nvarchar(200) NOT NULL,
            [IsBlocked] bit NOT NULL,
            [IsDeleted] bit NOT NULL DEFAULT 0
        );
        CREATE TABLE [WfxOrders] (
            [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
            [CustomerId] int NOT NULL REFERENCES [WfxCustomers] ([Id]),
            [Note] nvarchar(max) NULL,
            [Total] int NOT NULL CHECK ([Total] >= 0),
            [Batch] nvarchar(100) NOT NULL
        );
        CREATE TABLE [WfxVersioned] (
            [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
            [Name] nvarchar(200) NOT NULL,
            [Note] nvarchar(max) NULL,
            [Version] int NOT NULL
        );
        CREATE TABLE [WfxBigVersioned] (
            [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
            [Name] nvarchar(200) NOT NULL,
            [Version] bigint NOT NULL
        );
        CREATE TABLE [WfxTriggered] (
            [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
            [Name] nvarchar(200) NOT NULL,
            [Version] int NOT NULL
        );
        CREATE TABLE [WfxTriggerLog] (
            [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
            [Note] nvarchar(20) NOT NULL
        );
        CREATE TABLE [WfxNoIdentity] (
            [Id] int NOT NULL PRIMARY KEY,
            [Name] nvarchar(200) NOT NULL
        );
        CREATE TABLE [WfxClientKeys] (
            [Id] int NOT NULL PRIMARY KEY,
            [Name] nvarchar(200) NOT NULL
        );
        CREATE TABLE [WfxGuidKeys] (
            [Id] uniqueidentifier NOT NULL PRIMARY KEY CLUSTERED,
            [Batch] nvarchar(200) NOT NULL,
            [Seq] int NOT NULL
        );
        CREATE TABLE [WfxKeylessRows] (
            [Value] int NOT NULL,
            [Name] nvarchar(200) NOT NULL
        );
        CREATE TABLE [WfxSlow] (
            [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
            [Name] nvarchar(200) NOT NULL
        );
        GO
        -- TriggerReadBackTests: triggers that change, skip or remove the written row.
        CREATE TABLE [WfxTouched] (
            [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
            [Name] nvarchar(200) NOT NULL,
            [Touched] int NOT NULL DEFAULT 0
        );
        CREATE TABLE [WfxTouchedClientKeys] (
            [Code] nvarchar(50) COLLATE Latin1_General_100_BIN2 NOT NULL,
            [Number] int NOT NULL,
            [Name] nvarchar(200) NOT NULL,
            [Touched] int NOT NULL DEFAULT 0,
            PRIMARY KEY ([Code], [Number])
        );
        CREATE TABLE [WfxTouchedTimes] (
            [Sensor] int NOT NULL,
            [At] datetime2(3) NOT NULL,
            [Name] nvarchar(200) NOT NULL,
            [Touched] int NOT NULL DEFAULT 0,
            PRIMARY KEY ([Sensor], [At])
        );
        CREATE TABLE [WfxInsteadOf] (
            [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
            [Name] nvarchar(200) NOT NULL
        );
        GO
        CREATE TRIGGER [wfx_touch] ON [WfxTouched] AFTER INSERT, UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF TRIGGER_NESTLEVEL() > 1 RETURN;
            DELETE t FROM [WfxTouched] t INNER JOIN inserted i ON i.[Id] = t.[Id] WHERE i.[Name] = N'vanish';
            UPDATE t SET [Touched] = t.[Touched] + 1 FROM [WfxTouched] t INNER JOIN inserted i ON i.[Id] = t.[Id];
        END
        GO
        CREATE TRIGGER [wfx_touch_client] ON [WfxTouchedClientKeys] AFTER INSERT, UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF TRIGGER_NESTLEVEL() > 1 RETURN;
            UPDATE t SET [Touched] = t.[Touched] + 1 FROM [WfxTouchedClientKeys] t INNER JOIN inserted i ON i.[Code] = t.[Code] AND i.[Number] = t.[Number];
        END
        GO
        CREATE TRIGGER [wfx_touch_time] ON [WfxTouchedTimes] AFTER INSERT, UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF TRIGGER_NESTLEVEL() > 1 RETURN;
            UPDATE t SET [Touched] = t.[Touched] + 1 FROM [WfxTouchedTimes] t INNER JOIN inserted i ON i.[Sensor] = t.[Sensor] AND i.[At] = t.[At];
        END
        GO
        CREATE TRIGGER [wfx_instead_of] ON [WfxInsteadOf] INSTEAD OF INSERT AS
        BEGIN
            SET NOCOUNT ON;
            INSERT INTO [WfxInsteadOf] ([Name]) SELECT [Name] FROM inserted WHERE [Name] <> N'skip';
        END
        GO

        -- NullTokenTests: a token that stays NULL until the first update.
        CREATE TABLE [WfxStamped] (
            [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
            [Name] nvarchar(200) NOT NULL,
            [ModifiedAt] datetime2 NULL
        );
        GO
        CREATE TRIGGER [wfx_stamp] ON [WfxStamped] AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF TRIGGER_NESTLEVEL() > 1 RETURN;
            UPDATE t SET [ModifiedAt] = SYSUTCDATETIME() FROM [WfxStamped] t INNER JOIN inserted i ON i.[Id] = t.[Id];
        END
        GO

        -- WriteFilterSubqueryTests, WriteFilterCollectionTests: tables named like generated aliases, also in a schema.
        CREATE SCHEMA [wfs];
        GO
        CREATE TABLE [Doc] ([Id] int NOT NULL PRIMARY KEY, [TenantId] int NULL, [Text] nvarchar(200) NOT NULL);
        CREATE TABLE [w] ([Id] int NOT NULL PRIMARY KEY, [TenantId] int NULL, [Text] nvarchar(200) NOT NULL);
        CREATE TABLE [wfs].[Doc] ([Id] int NOT NULL PRIMARY KEY, [TenantId] int NULL, [Text] nvarchar(200) NOT NULL);
        CREATE TABLE [wfs].[w] ([Id] int NOT NULL PRIMARY KEY, [TenantId] int NULL, [Text] nvarchar(200) NOT NULL);
        -- FailedWriteTests: a generated value the model cannot read, and errors found at once and at the commit.
        CREATE TABLE [WfxKinds] ([Id] int NOT NULL PRIMARY KEY, [Name] nvarchar(200) NOT NULL UNIQUE, [Kind] nvarchar(40) NOT NULL DEFAULT 'Unknown to the model');
        CREATE TABLE [WfxNodes] ([Id] int NOT NULL PRIMARY KEY, [ParentId] int NULL REFERENCES [WfxNodes] ([Id]), [NextId] int NULL REFERENCES [WfxNodes] ([Id]));
        -- CancelledQueryTests: cross-joined with itself.
        CREATE TABLE [WfxSeeds] ([Id] int NOT NULL PRIMARY KEY, [Text] nvarchar(200) NOT NULL, [ParentId] int NULL);
        INSERT INTO [WfxSeeds] VALUES (1, 'seed 1', 1), (2, 'seed 2', 1), (3, 'seed 3', 2), (4, 'seed 4', 2), (5, 'seed 5', 3), (6, 'seed 6', 3), (7, 'seed 7', 4), (8, 'seed 8', 4);
        CREATE TABLE [WfcDocs] ([Id] int NOT NULL PRIMARY KEY, [TenantId] int NULL, [Text] nvarchar(200) NOT NULL);
        CREATE TABLE [WfsMembers] ([Id] int NOT NULL PRIMARY KEY, [UserId] int NOT NULL, [TenantId] int NULL);
        GO
        CREATE TRIGGER [wfx_slow] ON [WfxSlow] AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM inserted WHERE [Name] = N'slow') WAITFOR DELAY '00:00:05';
        END
        GO
        -- No SET NOCOUNT ON inside: the trigger's row is added to the ADO.NET rows-affected count of the UPDATE/DELETE.
        CREATE TRIGGER [wfx_log] ON [WfxTriggered] AFTER UPDATE, DELETE AS
        BEGIN
            INSERT INTO [WfxTriggerLog] ([Note]) VALUES (N'x');
        END
        GO
        """;
}

/// <summary>PostgreSQL via Testcontainers (<c>postgres:15</c>, or <c>EFMICRO_PG_IMAGE</c>).</summary>
public sealed class PostgreSqlWritesFixFixture : WritesFixFixture
{
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("EFMICRO_PG_IMAGE") ?? "postgres:15").Build();

    private NpgsqlDataSource? _dataSource;

    public override ProviderKind Provider => ProviderKind.PostgreSql;

    private NpgsqlDataSource DataSource => _dataSource ?? throw new InvalidOperationException("The fixture is not initialized.");

    public override async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _dataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        await using var connection = await _dataSource.OpenConnectionAsync();
        await RunScriptAsync(connection, PostgreSqlSchema);
    }

    public override MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        => builder.UseNpgsql(DataSource);

    public override MicroContextOptionsBuilder<TContext> UseConnection<TContext>(MicroContextOptionsBuilder<TContext> builder, DbConnection connection)
        => builder.UseNpgsql(connection);

    public override DbConnection CreateConnection() => DataSource.CreateConnection();

    public override async ValueTask DisposeAsync()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }

        await _container.DisposeAsync();
    }
}

/// <summary>SQL Server, only when <c>EFMICRO_SQLSERVER=1</c> or <c>EFMICRO_SQLSERVER_CONNECTION</c>; otherwise its tests are skipped.</summary>
public sealed class SqlServerWritesFixFixture : WritesFixFixture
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

        _database = await SqlServerTestDatabase.CreateAsync("EfMicroWritesFix");
        _connectionString = _database.ConnectionString;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await RunScriptAsync(connection, SqlServerSchema);
    }

    public override MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
    {
        EnsureAvailable();
        return builder.UseSqlServer(_connectionString!);
    }

    public override MicroContextOptionsBuilder<TContext> UseConnection<TContext>(MicroContextOptionsBuilder<TContext> builder, DbConnection connection)
        => builder.UseSqlServer(connection);

    public override DbConnection CreateConnection()
    {
        EnsureAvailable();
        return new SqlConnection(_connectionString);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    protected override void EnsureAvailable() => Assert.SkipUnless(SqlServerFixture.IsEnabled, SqlServerFixture.SkipReason);
}

[CollectionDefinition(Name)]
public sealed class PostgreSqlWritesFixCollection : ICollectionFixture<PostgreSqlWritesFixFixture>
{
    public const string Name = "Fixes.Writes.PostgreSql";
}

[CollectionDefinition(Name)]
public sealed class SqlServerWritesFixCollection : ICollectionFixture<SqlServerWritesFixFixture>
{
    public const string Name = "Fixes.Writes.SqlServer";
}

/// <summary>Base class of the fix-area tests.</summary>
public abstract class WritesFixTestBase(WritesFixFixture fixture)
{
    protected WritesFixFixture Fixture { get; } = fixture;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected static string Unique(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..12];
}
