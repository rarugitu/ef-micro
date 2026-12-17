using System.ComponentModel.DataAnnotations.Schema;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.IntegrationTests.Queries;

// Typed shapers (EntityMaterializer's fast path, typed scalar reads in projections): every column type and shape must
// read exactly as the reference path (TypeMapping.ReadValue + accessors) did, including NULLs, converters, enums,
// constructor binding, struct complex types, identity resolution and data that contradicts the model.

public enum ShaperColor
{
    Red = 1,
    Green = 2,
    Blue = 3,
}

public enum ShaperSize : long
{
    Small = 10,
    Huge = 5_000_000_000,
}

public readonly record struct Celsius(decimal Degrees);

public sealed class CelsiusConverter() : ValueConverter<Celsius, decimal>(c => c.Degrees, d => new Celsius(d));

/// <summary>A mutable struct complex type: its members are set in place on the boxed value.</summary>
public struct ShaperPoint
{
    public int X { get; set; }

    public int? Y { get; set; }
}

[ComplexType]
public sealed class ShaperLabel
{
    public string Text { get; set; } = "";

    public ShaperColor? Color { get; set; }
}

public sealed class ShaperRow
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public string? Note { get; set; }

    public int Count { get; set; }

    public long? Big { get; set; }

    public decimal Amount { get; set; }

    public bool Flag { get; set; }

    public bool? MaybeFlag { get; set; }

    public double? Ratio { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public Guid Ref { get; set; }

    public Guid? MaybeRef { get; set; }

    public byte[]? Blob { get; set; }

    public short Small { get; set; }

    public ShaperColor Color { get; set; }

    public ShaperColor? MaybeColor { get; set; }

    public ShaperSize Size { get; set; }

    /// <summary>Stored as text (explicit enum ↔ string conversion).</summary>
    public ShaperColor NamedColor { get; set; }

    public Celsius Temperature { get; set; }

    public Celsius? MaybeTemperature { get; set; }

    public ShaperPoint Point { get; set; }

    public ShaperLabel Label { get; set; } = new();

    public ShaperLabel? OptionalLabel { get; set; }
}

/// <summary>Bound through its constructor (id, name); the other members are set.</summary>
public sealed class ShaperCtorRow(int id, string name)
{
    public int Id { get; } = id;

    public string Name { get; } = name;

    public int? Score { get; set; }

    public ShaperColor Color { get; set; }
}

/// <summary>Maps the same table as <see cref="ShaperRow"/> but declares a nullable text column as non-nullable.</summary>
public sealed class ShaperStrictRow
{
    public int Id { get; set; }

    public string Note { get; set; } = "";
}

/// <summary>Maps the same table as <see cref="ShaperRow"/> but declares a nullable integer column as non-nullable.</summary>
public sealed class ShaperStrictCountRow
{
    public int Id { get; set; }

    public int MaybeColor { get; set; }
}

public sealed class ShaperContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<ShaperRow> ShaperRows { get; set; } = null!;

    public MicroSet<ShaperCtorRow> ShaperCtorRows { get; set; } = null!;

    public MicroSet<ShaperStrictRow> ShaperStrictRows { get; set; } = null!;

    public MicroSet<ShaperStrictCountRow> ShaperStrictCountRows { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ShaperRow>(row =>
        {
            row.Property(r => r.Id).ValueGeneratedNever();
            row.Property(r => r.NamedColor).HasConversion<string>().HasMaxLength(10);
            row.Property(r => r.Temperature).HasConversion<CelsiusConverter>().HasPrecision(10, 2);
            row.Property(r => r.MaybeTemperature).HasConversion<CelsiusConverter>().HasPrecision(10, 2);
            row.Property(r => r.Amount).HasPrecision(10, 2);
            row.ComplexProperty(r => r.Point);
        });
        modelBuilder.Entity<ShaperCtorRow>().Property(r => r.Id).ValueGeneratedNever();
        modelBuilder.Entity<ShaperStrictRow>(row =>
        {
            row.ToTable("ShaperRows");
            row.Property(r => r.Id).ValueGeneratedNever();
        });
        modelBuilder.Entity<ShaperStrictCountRow>(row =>
        {
            row.ToTable("ShaperRows");
            row.Property(r => r.Id).ValueGeneratedNever();
        });
    }
}

public abstract class MaterializerTests(ILibraryFixture fixture)
{
    private static readonly Dictionary<ILibraryFixture, Task> Schemas = [];
    private static readonly Guid Ref1 = Guid.Parse("11111111-2222-3333-4444-555555555555");

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected ILibraryFixture Fixture { get; } = fixture;

    private string Q(string name) => Fixture.Provider == ProviderKind.PostgreSql ? $"\"{name}\"" : $"[{name}]";

    private async Task<ShaperContext> DbAsync()
    {
        var options = Fixture.CreateOptions();
        Task schema;
        lock (Schemas)
        {
            if (!Schemas.TryGetValue(Fixture, out schema!))
            {
                schema = CreateSchemaAsync();
                Schemas[Fixture] = schema;
            }
        }

        await schema;
        return new ShaperContext(options);
    }

    private async Task CreateSchemaAsync()
    {
        var pg = Fixture.Provider == ProviderKind.PostgreSql;
        var text = pg ? "text" : "nvarchar(max)";
        var timestamp = pg ? "timestamp with time zone" : "datetime2";
        var boolean = pg ? "boolean" : "bit";
        var guid = pg ? "uuid" : "uniqueidentifier";
        var bytes = pg ? "bytea" : "varbinary(max)";
        var dbl = pg ? "double precision" : "float";
        string Bool(bool value) => pg ? (value ? "TRUE" : "FALSE") : (value ? "1" : "0");
        string Time(string value) => pg ? $"TIMESTAMPTZ '{value}+00'" : $"'{value}'";
        var script = $"""
            CREATE TABLE {Q("ShaperRows")} (
                {Q("Id")} integer PRIMARY KEY, {Q("Name")} {text} NULL, {Q("Note")} {text} NULL, {Q("Count")} integer NULL,
                {Q("Big")} bigint NULL, {Q("Amount")} numeric(10,2) NOT NULL, {Q("Flag")} {boolean} NOT NULL, {Q("MaybeFlag")} {boolean} NULL,
                {Q("Ratio")} {dbl} NULL, {Q("CreatedAt")} {timestamp} NOT NULL, {Q("UpdatedAt")} {timestamp} NULL, {Q("Ref")} {guid} NOT NULL,
                {Q("MaybeRef")} {guid} NULL, {Q("Blob")} {bytes} NULL, {Q("Small")} smallint NOT NULL, {Q("Color")} integer NOT NULL,
                {Q("MaybeColor")} integer NULL, {Q("Size")} bigint NOT NULL, {Q("NamedColor")} varchar(10) NOT NULL,
                {Q("Temperature")} numeric(10,2) NOT NULL, {Q("MaybeTemperature")} numeric(10,2) NULL,
                {Q("Point_X")} integer NOT NULL, {Q("Point_Y")} integer NULL,
                {Q("Label_Text")} {text} NOT NULL, {Q("Label_Color")} integer NULL,
                {Q("OptionalLabel_Text")} {text} NULL, {Q("OptionalLabel_Color")} integer NULL);
            CREATE TABLE {Q("ShaperCtorRows")} ({Q("Id")} integer PRIMARY KEY, {Q("Name")} {text} NOT NULL, {Q("Score")} integer NULL, {Q("Color")} integer NOT NULL);
            INSERT INTO {Q("ShaperRows")} VALUES
                (1, 'one', 'note', 5, 5000000000, 12.50, {Bool(true)}, {Bool(false)}, 0.25, {Time("2026-01-02 03:04:05")}, {Time("2026-02-03 04:05:06")},
                 '{Ref1}', '{Ref1}', {(pg ? "'\\x0102'::bytea" : "0x0102")}, 7, 2, 3, 5000000000, 'Blue', 21.50, -3.25, 4, 9, 'label', 1, 'opt', 3),
                (2, '', NULL, 0, NULL, 0.00, {Bool(false)}, NULL, NULL, {Time("2026-01-02 03:04:05")}, NULL,
                 '{Ref1}', NULL, NULL, 0, 1, NULL, 10, 'Red', 0.00, NULL, 0, NULL, '', NULL, NULL, NULL);
            INSERT INTO {Q("ShaperCtorRows")} VALUES (1, 'first', 10, 3), (2, 'second', NULL, 1);
            """;
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        foreach (var statement in new[] { $"DROP TABLE IF EXISTS {Q("ShaperRows")}", $"DROP TABLE IF EXISTS {Q("ShaperCtorRows")}", script })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync(Ct);
        }
    }

    [Fact]
    [Trait("Requirement", "MAP-9")]
    [Trait("Requirement", "VAL-3")]
    public async Task Every_column_type_reads_with_and_without_values()
    {
        await using var db = await DbAsync();

        var rows = await db.ShaperRows.Where(r => r.Id <= 2).OrderBy(r => r.Id).ToListAsync(Ct);

        var full = rows[0];
        Assert.Equal(("one", "note", 5, 5_000_000_000L, 12.50m), (full.Name, full.Note, full.Count, full.Big, full.Amount));
        Assert.Equal((true, (bool?)false, (double?)0.25, (short)7), (full.Flag, full.MaybeFlag, full.Ratio, full.Small));
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5), full.CreatedAt);
        Assert.Equal(new DateTime(2026, 2, 3, 4, 5, 6), full.UpdatedAt);
        Assert.Equal((Ref1, (Guid?)Ref1), (full.Ref, full.MaybeRef));
        Assert.Equal([1, 2], full.Blob);
        Assert.Equal((ShaperColor.Green, (ShaperColor?)ShaperColor.Blue, ShaperSize.Huge, ShaperColor.Blue), (full.Color, full.MaybeColor, full.Size, full.NamedColor));
        Assert.Equal((new Celsius(21.50m), (Celsius?)new Celsius(-3.25m)), (full.Temperature, full.MaybeTemperature));
        Assert.Equal((4, (int?)9), (full.Point.X, full.Point.Y));
        Assert.Equal(("label", (ShaperColor?)ShaperColor.Red), (full.Label.Text, full.Label.Color));
        Assert.Equal(("opt", (ShaperColor?)ShaperColor.Blue), (full.OptionalLabel!.Text, full.OptionalLabel.Color));

        // NULLs: nullable members get null (a NULL in a non-nullable string column is an error, see below).
        var empty = rows[1];
        Assert.Equal("", empty.Name);
        Assert.Equal(((string?)null, 0, (long?)null, (bool?)null, (double?)null), (empty.Note, empty.Count, empty.Big, empty.MaybeFlag, empty.Ratio));
        Assert.Null(empty.UpdatedAt);
        Assert.Null(empty.MaybeRef);
        Assert.Null(empty.Blob);
        Assert.Equal((ShaperColor.Red, (ShaperColor?)null, ShaperSize.Small, ShaperColor.Red), (empty.Color, empty.MaybeColor, empty.Size, empty.NamedColor));
        Assert.Null(empty.MaybeTemperature);
        Assert.Equal((0, (int?)null), (empty.Point.X, empty.Point.Y));
        Assert.Equal(("", (ShaperColor?)null), (empty.Label.Text, empty.Label.Color));
        Assert.Null(empty.OptionalLabel);
    }

    [Fact]
    [Trait("Requirement", "MAP-5")]
    public async Task Constructor_bound_and_set_members_mix()
    {
        await using var db = await DbAsync();

        var rows = await db.ShaperCtorRows.OrderBy(r => r.Id).ToListAsync(Ct);

        Assert.Equal([(1, "first", (int?)10, ShaperColor.Blue), (2, "second", null, ShaperColor.Red)], rows.Select(r => (r.Id, r.Name, r.Score, r.Color)));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Projected_scalars_read_typed_with_nulls_and_enums()
    {
        await using var db = await DbAsync();

        var rows = await db.ShaperRows.Where(r => r.Id <= 2).OrderBy(r => r.Id)
            .Select(r => new { r.Id, r.Note, r.Big, r.Color, r.MaybeColor, r.Size, r.NamedColor, r.MaybeTemperature, r.Amount, r.MaybeRef })
            .ToListAsync(Ct);

        Assert.Equal((1, "note", (long?)5_000_000_000, ShaperColor.Green, (ShaperColor?)ShaperColor.Blue, ShaperSize.Huge), (rows[0].Id, rows[0].Note, rows[0].Big, rows[0].Color, rows[0].MaybeColor, rows[0].Size));
        Assert.Equal((ShaperColor.Blue, (Celsius?)new Celsius(-3.25m), 12.50m, (Guid?)Ref1), (rows[0].NamedColor, rows[0].MaybeTemperature, rows[0].Amount, rows[0].MaybeRef));
        Assert.Equal((2, (string?)null, (long?)null, (ShaperColor?)null, (Celsius?)null, (Guid?)null), (rows[1].Id, rows[1].Note, rows[1].Big, rows[1].MaybeColor, rows[1].MaybeTemperature, rows[1].MaybeRef));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Projecting_a_null_into_a_non_nullable_value_keeps_its_error()
    {
        await using var db = await DbAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.ShaperRows.Where(r => r.Id == 2).Select(r => new { Big = (long)r.Big! }).ToListAsync(Ct));

        Assert.Contains("returned NULL", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "MAP-9")]
    public async Task A_null_in_a_column_the_model_declares_non_nullable_is_an_error()
    {
        await using var db = await DbAsync();

        // Reference type (M-12): as for value types, and as in EF Core, the error names the column and the property;
        // the same plan keeps working for rows without NULLs.
        var id = 2;
        var strictError = await Assert.ThrowsAsync<InvalidOperationException>(() => db.ShaperStrictRows.Where(r => r.Id == id).ToListAsync(Ct));
        Assert.Contains("'Note' returned NULL for the non-nullable property 'ShaperStrictRow.Note'", strictError.Message, StringComparison.Ordinal);
        id = 1;
        var strict = await db.ShaperStrictRows.Where(r => r.Id == id).ToListAsync(Ct);
        Assert.Equal("note", Assert.Single(strict).Note);

        // Value type: the reference error, naming the column and the property.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.ShaperStrictCountRows.Where(r => r.Id == 2).ToListAsync(Ct));
        Assert.Contains("'MaybeColor' returned NULL for the non-nullable property 'ShaperStrictCountRow.MaybeColor'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "REL-4")]
    public async Task Rows_of_one_table_are_distinct_but_set_operations_still_resolve_identities()
    {
        await using var db = await DbAsync();

        var plain = await db.ShaperRows.Where(r => r.Id == 1).ToListAsync(Ct);
        var twice = await db.ShaperRows.Where(r => r.Id == 1).Concat(db.ShaperRows.Where(r => r.Id == 1)).ToListAsync(Ct);

        Assert.Single(plain);
        Assert.Equal(2, twice.Count);
        Assert.Same(twice[0], twice[1]);
    }
}

[Collection(LibraryPostgreSqlCollection.Name)]
public sealed class PostgreSqlMaterializerTests(LibraryPostgreSqlFixture fixture) : MaterializerTests(fixture);

[Collection(LibrarySqlServerCollection.Name)]
public sealed class SqlServerMaterializerTests(LibrarySqlServerFixture fixture) : MaterializerTests(fixture);
