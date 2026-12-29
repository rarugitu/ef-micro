namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>
/// F49: only positional records, anonymous types, tuples and dates are known to keep their constructor's arguments. What
/// any other constructor does with them cannot be seen, so its members are known only when an object initializer sets them.
/// </summary>
public sealed class ConstructedObjectSqlTests
{
    private const string Remedy = "Use a positional record that does not declare 'Name' itself, an anonymous type, or an object initializer: new Trimmed { Name = ... }.";

    public static TheoryData<string> Providers => ["PostgreSql", "SqlServer"];

    private static void Rejected<T>(IQueryable<T> query, params string[] expected)
    {
        var error = Assert.Throws<InvalidOperationException>(() => query.ToQueryString());
        Assert.StartsWith("The LINQ expression '", error.Message, StringComparison.Ordinal);
        Assert.Contains("could not be translated to SQL by EF Micro", error.Message, StringComparison.Ordinal);
        Assert.True(expected.All(e => error.Message.Contains(e, StringComparison.Ordinal)), error.Message);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void A_member_that_an_ordinary_constructor_sets_is_a_translation_error(string provider)
    {
        using var db = QxuContext.Create(provider);
        var rows = db.Nums.Select(n => new Trimmed(n.Id, n.Name));

        Rejected(rows.Where(r => r.Name == "a"), "'Trimmed.Name'", Remedy);
        Rejected(rows.Where(r => r.Name.Length > 1), "'Trimmed.Name'", Remedy);
        Rejected(rows.OrderBy(r => r.Id).ThenBy(r => r.Name), "'Trimmed.Id'");
        Rejected(rows.OrderBy(r => new { r.Name }), "'Trimmed.Name'", Remedy);
        Rejected(rows.Select(r => new { r.Name }).Distinct(), "'Trimmed.Name'", Remedy);
        Rejected(rows.GroupBy(r => r.Name).Select(g => g.Count()), "'Trimmed.Name'", Remedy);
        Rejected(rows.GroupBy(r => new { r.Name }).Select(g => g.Count()), "'Trimmed.Name'", Remedy);
        Rejected(rows.GroupBy(r => 1).Select(g => g.Max(r => r.Name)), "'Trimmed.Name'", Remedy);
        Rejected(rows.Join(db.Docs, r => r.Name, d => d.Title, (r, d) => d.Id), "'Trimmed.Name'", Remedy);
        Rejected(db.Docs.Join(rows, d => new { X = d.Title }, r => new { X = r.Name }, (d, r) => d.Id), "'Trimmed.Name'", Remedy);
        Rejected(db.Docs.GroupJoin(rows, d => d.Title, r => r.Name, (d, r) => new { d.Id, Count = r.Count() }), "'Trimmed.Name'", Remedy);
        Rejected(rows.Distinct().Where(r => r.Name == "a"), "'Trimmed.Name'", Remedy);
        Rejected(rows.OrderBy(r => 1).Take(3).Where(r => r.Name == "a"), "'Trimmed.Name'", Remedy);
        Rejected(rows.Union(rows).Where(r => r.Name == "a"), "'Trimmed.Name'", Remedy);
        Rejected(db.Nums.Select(n => new { Row = new Trimmed(n.Id, n.Name) }).Where(x => x.Row.Name == "a"), "'Trimmed.Name'", Remedy);
        Rejected(db.Nums.Where(n => new Trimmed(n.Id, n.Name).Name == "a"), "'Trimmed.Name'", Remedy);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void An_object_that_an_ordinary_constructor_makes_cannot_be_a_key(string provider)
    {
        using var db = QxuContext.Create(provider);

        Rejected(db.Nums.GroupBy(n => new Trimmed(n.Id, n.Name)).Select(g => g.Count()), "'new Trimmed(...)'");
        Rejected(db.Nums.GroupBy(n => new { Row = new Trimmed(n.Id, n.Name) }).Select(g => g.Count()), "'new Trimmed(...)'");
        Rejected(db.Nums.OrderBy(n => new Trimmed(n.Id, n.Name)), "'new Trimmed(...)'");
        Rejected(db.Nums.Join(db.Docs, n => new Trimmed(n.Id, n.Name), d => new Trimmed(d.Id, d.Title), (n, d) => d.Id), "'new Trimmed(...)'");
        Rejected(db.Nums.Where(n => new Trimmed(n.Id, n.Name) { Extra = 1 } == new Trimmed(n.I, n.Note!) { Extra = 1 }), "'new Trimmed(...)'");
        Rejected(db.Nums.GroupBy(n => new TimeSpan(n.I, n.J, 0)).Select(g => g.Count()), "'new TimeSpan(...)'");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void The_error_covers_members_that_are_entities_and_collections(string provider)
    {
        using var db = QxuContext.Create(provider);
        var rows = db.Docs.Select(d => new DocRow(d, d.Refs));

        Rejected(rows.Where(r => r.Doc.Title == "a"), "'DocRow.Doc'");
        Rejected(rows.Where(r => r.Refs.Any()), "'DocRow.Refs'");
        Rejected(rows.Where(r => r.Refs.Count > 1), "'DocRow.Refs'");
        Rejected(rows.SelectMany(r => r.Refs), "'DocRow.Refs'");
        Rejected(rows.Select(r => new { Ids = r.Refs.Select(x => x.Id).ToList() }), "'DocRow.Refs'");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void A_later_projection_reads_the_member_only_as_client_code(string provider)
    {
        using var db = QxuContext.Create(provider);
        var sql = db.Nums.AllowClientEvaluation().Select(n => new Trimmed(n.Id, n.Name)).Select(r => new { r.Name, Text = string.Format("{0}", r.Id) }).ToQueryString();

        Assert.Contains("Name", sql, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Positional_records_keep_their_arguments(string provider)
    {
        using var db = QxuContext.Create(provider);
        var expected = db.Nums.Where(n => n.Name == "a").OrderBy(n => n.Id).Select(n => n.Id).ToQueryString();

        Assert.Equal(expected, db.Nums.Select(n => new Row(n.Id, n.Name)).Where(r => r.Name == "a").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new RowStruct(n.Id, n.Name)).Where(r => r.Name == "a").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new ReadOnlyRow(n.Id, n.Name)).Where(r => r.Name == "a").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new Generic<int>(n.Id, n.Name)).Where(r => r.Name == "a").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new Outer<string>.Inner<int>(n.Id, n.Name)).Where(r => r.Name == "a").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new Derived(n.Id, n.Name, 1)).Where(r => r.Name == "a").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new Overriding(n.Id, n.Name)).Where(r => r.Name == "a").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new { n.Id, n.Name }).Where(r => r.Name == "a").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new Nested(new Row(n.Id, n.Name), n.I)).Where(r => r.Item.Name == "a").OrderBy(r => r.Item.Id).Select(r => r.Item.Id).ToQueryString());
        Assert.Equal(expected, OrderedIds(db.Nums.Select(n => new Derived(n.Id, n.Name, 1))).ToQueryString());

        static IQueryable<int> OrderedIds<T>(IQueryable<T> rows)
            where T : Row
            => rows.Where(r => r.Name == "a").OrderBy(r => r.Id).Select(r => r.Id);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Positional_records_are_keys(string provider)
    {
        using var db = QxuContext.Create(provider);

        Assert.Equal(
            db.Nums.GroupBy(n => new { n.I, n.Name }).Select(g => new { g.Key.Name, Count = g.Count() }).ToQueryString(),
            db.Nums.GroupBy(n => new Row(n.I, n.Name)).Select(g => new { g.Key.Name, Count = g.Count() }).ToQueryString());
        Assert.Equal(
            db.Nums.Join(db.Docs, n => new { n.Id, n.Name, X = n.I }, d => new { d.Id, Name = d.Title, X = d.Id }, (n, d) => d.Id).ToQueryString(),
            db.Nums.Join(db.Docs, n => new Derived(n.Id, n.Name, n.I), d => new Derived(d.Id, d.Title, d.Id), (n, d) => d.Id).ToQueryString());
        Assert.Contains("ORDER BY", db.Nums.OrderBy(n => new RowStruct(n.Id, n.Name)).ToQueryString(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Tuples_and_dates_keep_their_arguments(string provider)
    {
        using var db = QxuContext.Create(provider);
        var expected = db.Nums.Where(n => n.Name == "a").Select(n => n.I).ToQueryString();

        Assert.Equal(expected, db.Nums.Select(n => new KeyValuePair<int, string>(n.I, n.Name)).Where(r => r.Value == "a").Select(r => r.Key).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new Tuple<int, string>(n.I, n.Name)).Where(r => r.Item2 == "a").Select(r => r.Item1).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new ValueTuple<int, string>(n.I, n.Name)).Where(r => r.Item2 == "a").Select(r => r.Item1).ToQueryString());

        var byMonth = db.Nums.GroupBy(n => new { n.At.Year, n.At.Month }).Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() }).ToQueryString();
        Assert.Equal(byMonth, db.Nums.GroupBy(n => new DateTime(n.At.Year, n.At.Month, 1)).Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() }).ToQueryString());
        Assert.Equal(byMonth, db.Nums.GroupBy(n => new DateOnly(n.At.Year, n.At.Month, 1)).Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() }).ToQueryString());
        Assert.Contains("ORDER BY", db.Nums.Select(n => new TimeOnly(n.I, n.J)).OrderBy(t => t.Hour).ToQueryString(), StringComparison.Ordinal);

        // The year of another calendar is not the year of the date.
        var calendar = new System.Globalization.JulianCalendar();
        Rejected(db.Nums.Where(n => new DateTime(n.I, 1, 1, calendar).Year == 1));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void The_members_of_an_object_initializer_are_known(string provider)
    {
        using var db = QxuContext.Create(provider);
        var expected = db.Nums.Where(n => n.Name == "a").Select(n => n.Id).ToQueryString();

        Assert.Equal(expected, db.Nums.Select(n => new Settable { Id = n.Id, Name = n.Name }).Where(r => r.Name == "a").Select(r => r.Id).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new Settable(n.J) { Id = n.Id, Name = n.Name }).Where(r => r.Name == "a").Select(r => r.Id).ToQueryString());
        Assert.Equal(expected, db.Nums.Select(n => new Row(n.J, n.Note!) { Id = n.Id, Name = n.Name }).Where(r => r.Name == "a").Select(r => r.Id).ToQueryString());
        Rejected(db.Nums.Select(n => new Settable(n.J) { Name = n.Name }).Where(r => r.Id == 1), "'Settable.Id'");
        Rejected(db.Nums.Select(n => new Settable { Name = n.Name }).Where(r => r.Id == 1), "'Settable.Id'");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void A_record_that_does_not_keep_the_argument_is_a_translation_error(string provider)
    {
        using var db = QxuContext.Create(provider);

        Rejected(db.Nums.Select(n => new Computing(n.Id, n.Name)).Where(r => r.Name == "a"), "'Computing.Name'");
        Rejected(db.Nums.Select(n => new WithoutSetter(n.Id, n.Name)).Where(r => r.Name == "a"), "'WithoutSetter.Name'");
        Rejected(db.Nums.Select(n => new WithField(n.Id, n.Name)).Where(r => r.Name == "a"), "'WithField.Name'");
        Rejected(db.Nums.Select(n => new Row(n.Name)).Where(r => r.Name == "a"), "'Row.Name'");
        Rejected(db.Nums.Select(n => new NotPassedOn(n.Id, n.Name)).Where(r => r.Name == "a"), "'NotPassedOn.Name'");
        Rejected(db.Nums.Select(n => new Deconstructed(n.Id, n.Name)).Where(r => r.Name == "a"), "'Deconstructed.Name'");
        Rejected(db.Nums.Select(n => new NotPositional(n.Name)).Where(r => r.Name == "a"), "'NotPositional.Name'");
        Rejected(db.Nums.GroupBy(n => new Computing(n.Id, n.Name)).Select(g => g.Count()), "'new Computing(...)'");

        // The other members are the compiler's own.
        Assert.Contains("WHERE", db.Nums.Select(n => new Computing(n.Id, n.Name)).Where(r => r.Id == 1).ToQueryString(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void An_ordinary_class_can_be_the_result(string provider)
    {
        using var db = QxuContext.Create(provider);
        var rows = db.Nums.Select(n => new Trimmed(n.Id, n.Name));

        IQueryable[] queries =
        [
            rows, rows.OrderBy(r => 1).Skip(1).Take(2), rows.Distinct(), rows.Union(rows), rows.Concat(rows), rows.Except(rows), rows.Intersect(rows),
            db.Docs.Select(d => new { d.Id, Refs = d.Refs.OrderBy(r => r.Id).Take(2).Select(r => new Trimmed(r.Id, d.Title)).ToList() }),
            db.Docs.LeftJoin(rows, d => d.Id, r => 1, (d, r) => new { d.Id, r }),
        ];
        Assert.All(queries, q => Assert.Contains("SELECT", q switch
        {
            IQueryable<Trimmed> trimmed => trimmed.ToQueryString(),
            _ => ToQueryString((dynamic)q),
        }, StringComparison.Ordinal));
    }

    private static string ToQueryString<T>(IQueryable<T> query) => query.ToQueryString();

    private sealed class Trimmed(int id, string name)
    {
        public int Id { get; } = id;

        public string Name { get; } = name.Trim();

        public int Extra { get; init; }
    }

    private sealed class DocRow(QxuDoc doc, List<QxuDocRef> refs)
    {
        public QxuDoc Doc { get; } = doc;

        public List<QxuDocRef> Refs { get; } = [.. refs.Take(1)];
    }

    private sealed class Settable
    {
        public Settable()
        {
        }

        public Settable(int id) => Id = id + 1;

        public int Id { get; init; }

        public string Name { get; init; } = "";
    }

    /// <summary>A class can look like a positional record; only the compiler's own Deconstruct tells them apart.</summary>
    private sealed class Deconstructed(int Id, string Name) : IEquatable<Deconstructed>
    {
        public int Id { get; init; } = Id;

        public string Name { get; init; } = Name.Trim();

        public void Deconstruct(out int Id, out string Name) => (Id, Name) = (this.Id, this.Name);

        public bool Equals(Deconstructed? other) => other is not null && Id == other.Id && Name == other.Name;

        public override bool Equals(object? obj) => Equals(obj as Deconstructed);

        public override int GetHashCode() => Id;
    }

    private record Row(int Id, string Name)
    {
        public Row(string name)
            : this(0, name.Trim())
        {
        }
    }

    private record struct RowStruct(int Id, string Name);

    private readonly record struct ReadOnlyRow(int Id, string Name);

    private sealed record Generic<T>(T Id, string Name);

    private static class Outer<TOuter>
    {
        public sealed record Inner<T>(T Id, TOuter Name);
    }

    private sealed record Derived(int Id, string Name, int More) : Row(Id, Name);

    private abstract record Named
    {
        public abstract string Name { get; init; }
    }

    private sealed record Overriding(int Id, string Name) : Named;

    private sealed record Nested(Row Item, int I);

    private sealed record Computing(int Id, string Name)
    {
        public string Name { get => field.Trim(); init; } = Name;
    }

    private sealed record WithoutSetter(int Id, string Name)
    {
        public string Name { get; } = Name.Trim();
    }

    private sealed record WithField(int Id, string Name)
    {
        public readonly string Name = Name.Trim();
    }

    private record Unnamed
    {
        public string Name { get; init; } = "";
    }

#pragma warning disable CS8907 // the parameter is not read: that is the case here
    private sealed record NotPassedOn(int Id, string Name) : Unnamed;
#pragma warning restore CS8907

    private sealed record NotPositional
    {
        public NotPositional(string name) => Name = name.Trim();

        public string Name { get; init; }
    }
}
