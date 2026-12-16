using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Data.Common;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Writes;

public enum WidgetKind
{
    Gadget,
    Gizmo,
    Doohickey,
}

/// <summary>An entity exercising write-side mapping: converters, complex types, generated values, non-public setters.</summary>
public class Widget
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public WidgetKind Kind { get; set; }

    [Precision(18, 4)]
    public decimal Price { get; set; }

    /// <summary>Optional complex type with a nested complex type (VAL-1, VAL-2).</summary>
    public Dimensions? Size { get; set; }

    public string? Notes { get; set; }

    public DateOnly CreatedOn { get; set; }

    /// <summary>UTC.</summary>
    public DateTime At { get; set; }

    public TimeSpan Duration { get; set; }

    /// <summary>Init-only (MAP-5).</summary>
    [MaxLength(50)]
    public string Code { get; init; } = "";

    /// <summary>Private setter (MAP-6).</summary>
    public string? Secret { get; private set; }

    /// <summary>Database default, read back after insert.</summary>
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public DateTime CreatedAt { get; set; }

    /// <summary>Computed column (length of Name), read back after insert and update.</summary>
    [DatabaseGenerated(DatabaseGeneratedOption.Computed)]
    public int NameLength { get; set; }

    /// <summary>Application-managed version counter (CON-2).</summary>
    [ConcurrencyCheck]
    public int Version { get; set; }

    public void SetSecret(string? secret) => Secret = secret;
}

[ComplexType]
public class Dimensions
{
    [Precision(10, 2)]
    public decimal Width { get; set; }

    [Precision(10, 2)]
    public decimal Height { get; set; }

    public Point Origin { get; set; } = new();
}

[ComplexType]
public class Point
{
    public int X { get; set; }

    public int Y { get; set; }
}

/// <summary>A table with a trigger and a row version (WRT-7, CON-1).</summary>
public class AuditedItem
{
    public int Id { get; set; }

    [MaxLength(100)]
    public required string Name { get; set; }

    public byte[]? RowVersion { get; set; }

    public uint Xmin { get; set; }
}

/// <summary>A table with a trigger and nothing generated but the key (row counts must ignore trigger rows, WRT-7).</summary>
public class AuditedNote
{
    public int Id { get; set; }

    [MaxLength(200)]
    public required string Text { get; set; }
}

/// <summary>A context for the write tests' own tables (created by <see cref="WriteSchema"/>).</summary>
public sealed class WritesContext(MicroContextOptions options, ProviderKind provider) : MicroContext(options)
{
    public MicroSet<Widget> Widgets { get; set; } = null!;

    public MicroSet<AuditedItem> AuditedItems { get; set; } = null!;

    public MicroSet<AuditedNote> AuditedNotes { get; set; } = null!;

    public ProviderKind Provider { get; } = provider;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Widget>().Property(w => w.Kind).HasConversion<string>().HasMaxLength(20);
        modelBuilder.Entity<AuditedItem>(item =>
        {
            item.ToTable("AuditedItems", t => t.HasTrigger("trg_audited_items"));
            if (Provider == ProviderKind.SqlServer)
            {
                item.Property(i => i.RowVersion).IsRowVersion();
                item.Ignore(i => i.Xmin);
            }
            else
            {
                item.Property(i => i.Xmin).IsRowVersion();
                item.Ignore(i => i.RowVersion);
            }
        });
        modelBuilder.Entity<AuditedNote>().ToTable("AuditedNotes", t => t.HasTrigger("trg_audited_notes"));
    }
}

/// <summary>Creates the write tests' tables once per database fixture, and helpers for raw SQL checks.</summary>
public static class WriteSchema
{
    private static readonly ConcurrentDictionary<IDatabaseFixture, Lazy<Task>> Created = new();

    /// <summary>Creates a <see cref="WritesContext"/> on the fixture's database (same provider and connection settings).</summary>
    public static async Task<WritesContext> CreateContextAsync(IDatabaseFixture fixture, Action<MicroContextOptionsBuilder>? configure = null)
    {
        await using (var shop = fixture.CreateContext())
        {
            await Created.GetOrAdd(fixture, f => new Lazy<Task>(() => CreateTablesAsync(f))).Value;
            var builder = new MicroContextOptionsBuilder<WritesContext>().UseProvider(shop.Options.Provider!);
            configure?.Invoke(builder);
            return new WritesContext(builder.Options, fixture.Provider);
        }
    }

    /// <summary>Quotes an identifier for the fixture's provider.</summary>
    public static string Q(this IDatabaseFixture fixture, string identifier)
        => fixture.Provider == ProviderKind.SqlServer ? $"[{identifier}]" : $"\"{identifier}\"";

    /// <summary>Runs a scalar query on a new connection (test arrangement and checks only; the library never runs raw SQL).</summary>
    public static async Task<long> CountAsync(this IDatabaseFixture fixture, string sql, CancellationToken cancellationToken)
    {
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
    }

    /// <summary>Reads two columns as a dictionary.</summary>
    public static async Task<Dictionary<string, long>> ReadMapAsync(this IDatabaseFixture fixture, string sql, CancellationToken cancellationToken)
    {
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(reader.GetString(0), Convert.ToInt64(reader.GetValue(1)));
        }

        return result;
    }

    public static async Task ExecuteAsync(this IDatabaseFixture fixture, string sql, CancellationToken cancellationToken)
    {
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task CreateTablesAsync(IDatabaseFixture fixture)
    {
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        foreach (var statement in fixture.Provider == ProviderKind.SqlServer ? SqlServer : PostgreSql)
        {
            await Execute(connection, statement);
        }

        static async Task Execute(DbConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static readonly string[] PostgreSql =
    [
        """
        CREATE TABLE "Widgets" (
            "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Name" text NOT NULL,
            "Kind" character varying(20) NOT NULL,
            "Price" numeric(18,4) NOT NULL,
            "Size_Width" numeric(10,2) NULL,
            "Size_Height" numeric(10,2) NULL,
            "Size_Origin_X" integer NULL,
            "Size_Origin_Y" integer NULL,
            "Notes" text NULL,
            "CreatedOn" date NOT NULL,
            "At" timestamp with time zone NOT NULL,
            "Duration" interval NOT NULL,
            "Code" character varying(50) NOT NULL,
            "Secret" text NULL,
            "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
            "NameLength" integer GENERATED ALWAYS AS (length("Name")) STORED,
            "Version" integer NOT NULL
        )
        """,
        """CREATE TABLE "AuditedItems" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "Name" character varying(100) NOT NULL)""",
        """CREATE TABLE "AuditedNotes" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "Text" character varying(200) NOT NULL)""",
        """CREATE TABLE "AuditTrail" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "TableName" text NOT NULL, "ItemId" integer NOT NULL, "Action" text NOT NULL)""",
        """
        CREATE FUNCTION audit_row() RETURNS trigger AS $$
        BEGIN
            IF TG_OP = 'DELETE' THEN
                INSERT INTO "AuditTrail" ("TableName", "ItemId", "Action") VALUES (TG_TABLE_NAME, OLD."Id", TG_OP);
                RETURN OLD;
            END IF;
            INSERT INTO "AuditTrail" ("TableName", "ItemId", "Action") VALUES (TG_TABLE_NAME, NEW."Id", TG_OP);
            RETURN NEW;
        END
        $$ LANGUAGE plpgsql
        """,
        """CREATE TRIGGER trg_audited_items AFTER INSERT OR UPDATE OR DELETE ON "AuditedItems" FOR EACH ROW EXECUTE FUNCTION audit_row()""",
        """CREATE TRIGGER trg_audited_notes AFTER INSERT OR UPDATE OR DELETE ON "AuditedNotes" FOR EACH ROW EXECUTE FUNCTION audit_row()""",
    ];

    private static readonly string[] SqlServer =
    [
        """
        CREATE TABLE [Widgets] (
            [Id] int IDENTITY PRIMARY KEY,
            [Name] nvarchar(max) NOT NULL,
            [Kind] nvarchar(20) NOT NULL,
            [Price] decimal(18,4) NOT NULL,
            [Size_Width] decimal(10,2) NULL,
            [Size_Height] decimal(10,2) NULL,
            [Size_Origin_X] int NULL,
            [Size_Origin_Y] int NULL,
            [Notes] nvarchar(max) NULL,
            [CreatedOn] date NOT NULL,
            [At] datetime2 NOT NULL,
            [Duration] time NOT NULL,
            [Code] nvarchar(50) NOT NULL,
            [Secret] nvarchar(max) NULL,
            [CreatedAt] datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            [NameLength] AS CAST(LEN([Name]) AS int),
            [Version] int NOT NULL
        )
        """,
        "CREATE TABLE [AuditedItems] ([Id] int IDENTITY PRIMARY KEY, [Name] nvarchar(100) NOT NULL, [RowVersion] rowversion NOT NULL)",
        "CREATE TABLE [AuditedNotes] ([Id] int IDENTITY PRIMARY KEY, [Text] nvarchar(200) NOT NULL)",
        "CREATE TABLE [AuditTrail] ([Id] int IDENTITY PRIMARY KEY, [TableName] nvarchar(100) NOT NULL, [ItemId] int NOT NULL, [Action] nvarchar(10) NOT NULL)",
        // No SET NOCOUNT ON: the trigger's rows count towards the command's rows affected, which EF Micro must ignore (WRT-7).
        """
        CREATE TRIGGER [trg_audited_items] ON [AuditedItems] AFTER INSERT, UPDATE, DELETE AS
        BEGIN
            INSERT INTO [AuditTrail] ([TableName], [ItemId], [Action]) SELECT 'AuditedItems', [Id], 'UPSERT' FROM inserted;
            INSERT INTO [AuditTrail] ([TableName], [ItemId], [Action]) SELECT 'AuditedItems', [Id], 'DELETE' FROM deleted WHERE [Id] NOT IN (SELECT [Id] FROM inserted);
        END
        """,
        """
        CREATE TRIGGER [trg_audited_notes] ON [AuditedNotes] AFTER INSERT, UPDATE, DELETE AS
        BEGIN
            INSERT INTO [AuditTrail] ([TableName], [ItemId], [Action]) SELECT 'AuditedNotes', [Id], 'UPSERT' FROM inserted;
            INSERT INTO [AuditTrail] ([TableName], [ItemId], [Action]) SELECT 'AuditedNotes', [Id], 'DELETE' FROM deleted WHERE [Id] NOT IN (SELECT [Id] FROM inserted);
        END
        """,
    ];
}
