using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// A second small domain of the query-structure tests: paging, grouping and joins over rows with complex values, columns
// named like the ones the translator generates (c, m, Id0) and differently converted columns.

public enum QsKind
{
    Low,
    Mid,
    High,
}

public record struct QsPoint(int X, int Y);

public record struct QsDim(int? W, int? H);

public record class QsAddress
{
    public string? City { get; set; }

    public string? Zip { get; set; }
}

public class QsItem
{
    public int Id { get; set; }

    public int G { get; set; }

    public int H { get; set; }

    public int? N { get; set; }

    public string? S { get; set; }

    public QsKind Kind { get; set; }

    public int C { get; set; }

    public int M { get; set; }

    public QsPoint? Opt { get; set; }

    public int? ParentId { get; set; }

    public QsItem? Parent { get; set; }

    public List<QsPart> Parts { get; set; } = [];
}

public class QsPart
{
    public int Id { get; set; }

    public int ItemId { get; set; }

    public QsItem Item { get; set; } = null!;

    public int Q { get; set; }

    public int C { get; set; }

    public int M { get; set; }

    public string? Name { get; set; }

    public QsAddress Addr { get; set; } = new();

    public QsDim Dim { get; set; }
}

public class QsDoc
{
    public int Id { get; set; }

    public string Title { get; set; } = "";

    public bool Hidden { get; set; }
}

public class QsPage
{
    public int Id { get; set; }

    public int DocId { get; set; }

    public QsDoc Doc { get; set; } = null!;
}

/// <summary>Real columns named like the ones a derived table gets when two tables have an Id and a Name.</summary>
public class QsTwin
{
    public int Id { get; set; }

    public int Id0 { get; set; }

    public string Name { get; set; } = "";

    public string Name0 { get; set; } = "";
}

public class QsPair
{
    public int Id { get; set; }

    public int Name { get; set; }

    public int Value { get; set; }
}

/// <summary>An initializer whose members can be written in any order, or left out.</summary>
public record class QsXy
{
    public int X { get; set; }

    public int Y { get; set; }

    public int Z { get; set; }
}

public record class QsNamed
{
    public string? Name { get; set; }

    public List<int> Items { get; set; } = [];

    public override string ToString() => $"{Name}:[{string.Join(",", Items.Order())}]";
}

/// <summary>The same .NET types stored in different ways.</summary>
public class QsStored
{
    public int Id { get; set; }

    /// <summary>A bigint of hundredths.</summary>
    public decimal Cents { get; set; }

    /// <summary>A bigint of hundredths, by a conversion of its own.</summary>
    public decimal Cents2 { get; set; }

    /// <summary>A bigint of thousandths.</summary>
    public decimal Mills { get; set; }

    public decimal Plain { get; set; }

    public QsKind Text { get; set; }

    /// <summary>Text as well, with another length and an explicit converter.</summary>
    public QsKind Text2 { get; set; }

    /// <summary>Text in lower case.</summary>
    public QsKind Lower { get; set; }

    public QsKind Number { get; set; }

    public QsKind? OptNumber { get; set; }

    /// <summary>A bigint.</summary>
    public QsKind Wide { get; set; }

    public bool Flag { get; set; }

    /// <summary>0 for true.</summary>
    public bool Inverted { get; set; }

    /// <summary>1 for true.</summary>
    public bool Bit { get; set; }

    public int Int { get; set; }

    public int? OptInt { get; set; }

    public long Long { get; set; }

    /// <summary>A number stored as text.</summary>
    public int IntText { get; set; }

    public string Short { get; set; } = "";

    public string Name { get; set; } = "";
}

public static class QsShapes
{
    public static readonly QsItem[] Items =
    [
        new() { Id = 1, G = 1, H = 9, N = null, S = "a", Kind = QsKind.Low, C = 10, M = 1, Opt = null, ParentId = null },
        new() { Id = 2, G = 1, H = 1, N = 5, S = null, Kind = QsKind.Mid, C = 20, M = 2, Opt = new QsPoint(3, 4), ParentId = 1 },
        new() { Id = 3, G = 2, H = 1, N = 0, S = "b", Kind = QsKind.High, C = 10, M = 1, Opt = new QsPoint(0, 0), ParentId = 1 },
        new() { Id = 4, G = 2, H = 2, N = null, S = null, Kind = QsKind.Mid, C = 30, M = 3, Opt = new QsPoint(5, 1), ParentId = 2 },
        new() { Id = 5, G = 3, H = 5, N = null, S = "a", Kind = QsKind.Low, C = 20, M = 2, Opt = null, ParentId = null },
    ];

    // Items 4 and 5 have no parts. Part 2 has only NULLs in its complex values and its name.
    public static readonly QsPart[] Parts =
    [
        new() { Id = 1, ItemId = 1, Q = 1, C = 1, M = 7, Name = "x", Addr = new() { City = "Rome", Zip = null }, Dim = new QsDim(1, null) },
        new() { Id = 2, ItemId = 2, Q = 2, C = 2, M = 7, Name = null, Addr = new(), Dim = new QsDim(null, null) },
        new() { Id = 3, ItemId = 1, Q = 2, C = 1, M = 8, Name = "x", Addr = new() { City = "Oslo", Zip = "1" }, Dim = new QsDim(2, 3) },
        new() { Id = 4, ItemId = 3, Q = 3, C = 3, M = 8, Name = "y", Addr = new() { City = null, Zip = "2" }, Dim = new QsDim(null, 4) },
        new() { Id = 5, ItemId = 1, Q = 3, C = 2, M = 7, Name = "z", Addr = new() { City = "Bern", Zip = "3" }, Dim = new QsDim(5, 6) },
    ];

    public static readonly QsDoc[] Docs =
    [
        new() { Id = 1, Title = "one" },
        new() { Id = 2, Title = "two", Hidden = true },
        new() { Id = 3, Title = "three" },
    ];

    public static readonly QsPage[] Pages =
    [
        new() { Id = 1, DocId = 1 },
        new() { Id = 2, DocId = 2 },
        new() { Id = 3, DocId = 3 },
    ];

    // Id0 is another row's Id.
    public static readonly QsTwin[] Twins =
    [
        new() { Id = 1, Id0 = 2, Name = "one", Name0 = "-" },
        new() { Id = 2, Id0 = 3, Name = "two", Name0 = "-" },
        new() { Id = 3, Id0 = 1, Name = "three", Name0 = "-" },
    ];

    public static readonly QsPair[] Pairs =
    [
        new() { Id = 1, Name = 1, Value = 1 },
        new() { Id = 1, Name = 2, Value = 2 },
        new() { Id = 2, Name = 1, Value = 3 },
        new() { Id = 2, Name = 2, Value = 4 },
    ];

    public static readonly QsStored[] Stored =
    [
        new()
        {
            Id = 1, Cents = 2.5m, Cents2 = 2.5m, Mills = 2.5m, Plain = 2.5m, Text = QsKind.Mid, Text2 = QsKind.Mid, Lower = QsKind.Mid, Number = QsKind.Mid,
            OptNumber = null, Wide = QsKind.Mid, Flag = true, Inverted = true, Bit = true, Int = 1, OptInt = null, Long = 1, IntText = 1, Short = "a", Name = "a",
        },
        new()
        {
            Id = 2, Cents = 1.25m, Cents2 = 4m, Mills = 7.5m, Plain = 3m, Text = QsKind.Low, Text2 = QsKind.High, Lower = QsKind.Low, Number = QsKind.High,
            OptNumber = QsKind.High, Wide = QsKind.Low, Flag = false, Inverted = true, Bit = true, Int = 5, OptInt = 5, Long = 2, IntText = 3, Short = "b", Name = "c",
        },
        new()
        {
            Id = 3, Cents = 4m, Cents2 = 1.25m, Mills = 1.25m, Plain = 4m, Text = QsKind.High, Text2 = QsKind.Low, Lower = QsKind.High, Number = QsKind.Low,
            OptNumber = QsKind.Mid, Wide = QsKind.High, Flag = false, Inverted = false, Bit = false, Int = 2, OptInt = 3, Long = 5, IntText = 2, Short = "c", Name = "b",
        },
    ];

    static QsShapes()
    {
        foreach (var item in Items)
        {
            item.Parent = Items.SingleOrDefault(i => i.Id == item.ParentId);
        }

        foreach (var part in Parts)
        {
            part.Item = Items.Single(i => i.Id == part.ItemId);
            part.Item.Parts.Add(part);
        }

        foreach (var page in Pages)
        {
            page.Doc = Docs.Single(d => d.Id == page.DocId);
        }
    }

    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<QsItem>(item =>
        {
            item.Property(i => i.Id).ValueGeneratedNever();
            item.ComplexProperty(i => i.Opt);
            item.HasMany(i => i.Parts).WithOne(p => p.Item).HasForeignKey(p => p.ItemId);
            item.HasOne(i => i.Parent).WithMany().HasForeignKey(i => i.ParentId);
        });
        modelBuilder.Entity<QsPart>(part =>
        {
            part.Property(p => p.Id).ValueGeneratedNever();
            part.ComplexProperty(p => p.Addr);
            part.ComplexProperty(p => p.Dim);
        });
        modelBuilder.Entity<QsDoc>(doc =>
        {
            doc.Property(d => d.Id).ValueGeneratedNever();
            doc.HasQueryFilter(d => !d.Hidden);
        });
        modelBuilder.Entity<QsPage>().Property(p => p.Id).ValueGeneratedNever();
        modelBuilder.Entity<QsTwin>().Property(t => t.Id).ValueGeneratedNever();
        modelBuilder.Entity<QsPair>().HasKey(p => new { p.Id, p.Name });
        modelBuilder.Entity<QsStored>(stored =>
        {
            stored.Property(s => s.Id).ValueGeneratedNever();
            stored.Property(s => s.Cents).HasConversion(v => (long)(v * 100), v => v / 100m);
            stored.Property(s => s.Cents2).HasConversion(x => (long)(x * 100), x => x / 100m);
            stored.Property(s => s.Mills).HasConversion(v => (long)(v * 1000), v => v / 1000m);
            stored.Property(s => s.Plain).HasPrecision(18, 4);
            stored.Property(s => s.Text).HasConversion<string>().HasMaxLength(10);
            stored.Property(s => s.Text2).HasConversion(new EnumToStringConverter<QsKind>()).HasMaxLength(20);
            stored.Property(s => s.Lower).HasConversion(v => v.ToString().ToLowerInvariant(), v => Enum.Parse<QsKind>(v, true)).HasMaxLength(10);
            stored.Property(s => s.Wide).HasConversion<long>();
            stored.Property(s => s.Inverted).HasConversion(v => v ? 0 : 1, v => v == 0);
            stored.Property(s => s.Bit).HasConversion<int>();
            stored.Property(s => s.IntText).HasConversion<string>().HasMaxLength(10);
            stored.Property(s => s.Short).HasMaxLength(5);
            stored.Property(s => s.Name).HasMaxLength(50);
        });
    }

    public static async Task SeedAsync(QsDb db)
    {
        await db.QsItems.InsertRangeAsync(Items);
        await db.QsParts.InsertRangeAsync(Parts);
        await db.QsDocs.InsertRangeAsync(Docs);
        await db.QsPages.InsertRangeAsync(Pages);
        await db.QsTwins.InsertRangeAsync(Twins);
        await db.QsPairs.InsertRangeAsync(Pairs);
        await db.QsStored.InsertRangeAsync(Stored);
    }

    public static string Script(bool sqlServer)
    {
        var bit = sqlServer ? "bit" : "boolean";
        string Text(int length) => sqlServer ? $"nvarchar({length})" : $"varchar({length})";
        return string.Join("\n",
        [
            Table("QsItems", "Id int PRIMARY KEY", "G int NOT NULL", "H int NOT NULL", "N int NULL", $"S {Text(50)} NULL", "Kind int NOT NULL", "C int NOT NULL",
                "M int NOT NULL", "Opt_X int NULL", "Opt_Y int NULL", "ParentId int NULL"),
            Table("QsParts", "Id int PRIMARY KEY", "ItemId int NOT NULL", "Q int NOT NULL", "C int NOT NULL", "M int NOT NULL", $"Name {Text(50)} NULL",
                $"Addr_City {Text(50)} NULL", $"Addr_Zip {Text(50)} NULL", "Dim_W int NULL", "Dim_H int NULL"),
            Table("QsDocs", "Id int PRIMARY KEY", $"Title {Text(50)} NOT NULL", $"Hidden {bit} NOT NULL"),
            Table("QsPages", "Id int PRIMARY KEY", "DocId int NOT NULL"),
            Table("QsTwins", "Id int PRIMARY KEY", "Id0 int NOT NULL", $"Name {Text(50)} NOT NULL", $"Name0 {Text(50)} NOT NULL"),
            Table("QsPairs", "Id int NOT NULL", "Name int NOT NULL", "Value int NOT NULL"),
            Table("QsStored", "Id int PRIMARY KEY", "Cents bigint NOT NULL", "Cents2 bigint NOT NULL", "Mills bigint NOT NULL", "Plain decimal(18,4) NOT NULL",
                $"Text {Text(10)} NOT NULL", $"Text2 {Text(20)} NOT NULL", $"Lower {Text(10)} NOT NULL", "Number int NOT NULL", "OptNumber int NULL",
                "Wide bigint NOT NULL", $"Flag {bit} NOT NULL", "Inverted int NOT NULL", "Bit int NOT NULL", "Int int NOT NULL", "OptInt int NULL",
                "Long bigint NOT NULL", $"IntText {Text(10)} NOT NULL", $"Short {Text(5)} NOT NULL", $"Name {Text(50)} NOT NULL"),
        ]);

        string Table(string name, params string[] columns)
            => $"CREATE TABLE {Q(name)} ({string.Join(", ", columns.Select(c => Q(c[..c.IndexOf(' ')]) + c[c.IndexOf(' ')..]))});";

        string Q(string name) => sqlServer ? $"[{name}]" : $"\"{name}\"";
    }
}
