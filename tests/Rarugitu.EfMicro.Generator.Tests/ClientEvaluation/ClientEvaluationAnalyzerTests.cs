using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Rarugitu.EfMicro.Generator.Analyzers;
using static Rarugitu.EfMicro.Generator.Tests.ClientEvaluation.ClientEvaluationHarness;

namespace Rarugitu.EfMicro.Generator.Tests.ClientEvaluation;

/// <summary>EFM1012 (QRY-8): client code in a query fails the build, unless it is allowed.</summary>
public sealed class ClientEvaluationAnalyzerTests
{
    /// <summary>Values of <c>db.Customers.Select(c => new { V = … })</c> that need client code, with what is reported.</summary>
    private static readonly (string Code, string Reported)[] ClientCode =
    [
        // Methods, delegates and text formatting.
        ("Code.Shout(c.Name)", "Code.Shout(c.Name)"),
        ("Code.Describe(c)", "Code.Describe(c)"),
        ("Code.Describe(c.Orders)", "Code.Describe(c.Orders)"),
        ("Code.Shout(c.Region!.Name)", "Code.Shout(c.Region!.Name)"),
        ("Code.Shout(c.Name.ToUpper())", "Code.Shout(c.Name.ToUpper())"),
        ("Code.Shout(c.Name).ToUpper()", "Code.Shout(c.Name)"),
        ("Code.Shout(Code.Shout(c.Name))", "Code.Shout(c.Name)"),
        ("Code.Twice(c.Count) + c.Id", "Code.Twice(c.Count)"),
        ("Code.Twice(c.Orders.Count)", "Code.Twice(c.Orders.Count)"),
        ("Code.Describe(Guid.NewGuid())", "Code.Describe(Guid.NewGuid())"),
        ("Code.Twice(db.Orders.Count())", "Code.Twice(db.Orders.Count())"),
        ("shout(c.Name)", "shout(c.Name)"),
        ("$\"{c.Name} ({c.Count})\"", "$\"{c.Name} ({c.Count})\""),
        ("$\"{c.Name} {5}\"", "$\"{c.Name} {5}\""),
        ("string.Format(\"{0}-{1}\", c.Name, c.Id)", "string.Format(\"{0}-{1}\", c.Name, c.Id)"),
        ("string.Join(\", \", c.Orders.Select(o => o.Sku))", "string.Join(\", \", c.Orders.Select(o => o.Sku))"),
        ("c.Name.Equals(\"a\", StringComparison.OrdinalIgnoreCase)", "c.Name.Equals(\"a\", StringComparison.OrdinalIgnoreCase)"),
        ("c.Name.PadLeft(5)", "c.Name.PadLeft(5)"),
        ("int.Parse(c.Name)", "int.Parse(c.Name)"),
        ("c.At.ToString(\"yyyy\")", "c.At.ToString(\"yyyy\")"),
        ("c.Closed!.Value.Ticks", "c.Closed!.Value.Ticks"),
        ("c.At.ToString()", "c.At.ToString()"),
        ("DateOnly.FromDateTime(c.At)", "DateOnly.FromDateTime(c.At)"),
        ("Guid.Parse(c.Name)", "Guid.Parse(c.Name)"),
        ("c.Data.Length", "c.Data.Length"),
        ("c.Name.GetHashCode()", "c.Name.GetHashCode()"),

        // Operators and conversions.
        ("c.Count << 1", "c.Count << 1"),
        ("c.Took * 2", "c.Took * 2"),
        ("c.Time - c.Time", "c.Time - c.Time"),
        ("(Money)c.Price", "(Money)c.Price"),
        ("((Money)c.Price).Amount", "(Money)c.Price"),

        // Text and equality of objects.
        ("c.ToString()", "c.ToString()"),
        ("c.Region!.ToString()", "c.Region!.ToString()"),
        ("c.Email.ToString()", "c.Email.ToString()"),
        ("new { c.Id }.ToString()", "new { c.Id }.ToString()"),
        ("c.GetType().Name", "c.GetType()"),

        // The characters of a text and the bytes of an array are not rows.
        ("c.Name.First()", "c.Name.First()"),
        ("c.Name.Count(x => x == 'a')", "c.Name.Count(x => x == 'a')"),
        ("c.Name.Skip(1).First()", "c.Name.Skip(1)"),
        ("c.Data.Any()", "c.Data.Any()"),

        // Methods called per row that return a collection or a query (one more query for each row).
        ("c.Name.Split(',', StringSplitOptions.None)[0]", "c.Name.Split(',', StringSplitOptions.None)"),
        ("c.Name.Split(',', StringSplitOptions.None).Length", "c.Name.Split(',', StringSplitOptions.None)"),
        ("Enumerable.Contains(c.Name.Split(',', StringSplitOptions.None), \"a\")", "c.Name.Split(',', StringSplitOptions.None)"),
        ("Local(c.Orders)", "Local(c.Orders)"),
        ("Local(c.Orders).Count", "Local(c.Orders)"),
        ("Local(c.Orders).Where(o => o.Id > 1).Any()", "Local(c.Orders)"),
        ("Of(db, c.Id).Count()", "Of(db, c.Id)"),
        ("Of(db, c.Id).Where(o => o.Id > 1).Max(o => o.Id)", "Of(db, c.Id)"),

        // Operators SQL does not have, over a collection that is loaded for them.
        ("c.Orders.Aggregate(0, (a, o) => a + o.Id)", "c.Orders.Aggregate(0, (a, o) => a + o.Id)"),
        ("c.Orders.MaxBy(o => o.Total)!.Sku", "c.Orders.MaxBy(o => o.Total)"),
        ("c.Orders.Select(o => o.Id).SequenceEqual(new[] { 1 })", "c.Orders.Select(o => o.Id).SequenceEqual(new[] { 1 })"),
        ("c.Orders[0].Sku", "c.Orders[0]"),
        ("c.Orders.Exists(o => o.Id == 1)", "c.Orders.Exists(o => o.Id == 1)"),

        // Properties that are not mapped.
        ("c.Display", "c.Display"),
        ("c.Extra", "c.Extra"),
        ("c.Region!.Title", "c.Region!.Title"),
        ("c.Orders.OrderBy(o => o.Id).First().Label", "c.Orders.OrderBy(o => o.Id).First().Label"),

        // Local collections.
        ("names[c.Id]", "names[c.Id]"),
        ("list[c.Count]", "list[c.Count]"),
        ("names.ContainsKey(c.Id)", "names.ContainsKey(c.Id)"),
        ("names.Any(n => n.Key == c.Id)", "names.Any(n => n.Key == c.Id)"),
        ("list.First(n => n == c.Name)", "list.First(n => n == c.Name)"),
        ("list.Where(n => n != c.Name).Count()", "list.Where(n => n != c.Name)"),

        // Where code can be in a projection.
        ("c.Flag ? Code.Shout(c.Name) : null", "Code.Shout(c.Name)"),
        ("c.Name ?? Code.Shout(c.Nick)", "Code.Shout(c.Nick)"),
        ("Never ? c.Name : Code.Shout(c.Name)", "Code.Shout(c.Name)"),
        ("(Code.IsBig(c.Orders[0]) ? new { c.Name } : null) == null", "c.Orders[0]"),
        ("(object)Code.Describe(c) == null", "Code.Describe(c)"),
        ("c.Orders.Select(o => Code.Shout(o.Sku)).FirstOrDefault() == null", "Code.Shout(o.Sku)"),
        ("(object)Code.Twice(c.Id)", "Code.Twice(c.Id)"),
        ("new { X = Code.Shout(c.Name) }", "Code.Shout(c.Name)"),
        ("new Dto { Id = c.Id, Text = Code.Shout(c.Name) }", "Code.Shout(c.Name)"),
        ("new Row(c.Id, Code.Shout(c.Name))", "Code.Shout(c.Name)"),
        ("new List<string> { c.Name, Code.Shout(c.Name) }", "Code.Shout(c.Name)"),
        ("new[] { c.Name, Code.Shout(c.Name) }", "Code.Shout(c.Name)"),
        ("c.Orders.Select(o => Code.Shout(o.Sku)).ToList()", "Code.Shout(o.Sku)"),
        ("c.Orders.Select(o => new { o.Id, N = Code.Shout(c.Name + o.Sku) }).ToList()", "Code.Shout(c.Name + o.Sku)"),
        ("db.Orders.Where(o => o.CustomerId == c.Id).Select(o => o.Label).ToArray()", "o.Label"),
        ("c.Orders.Any(o => Code.IsBig(o))", "Code.IsBig(o)"),
        ("c.Orders.Sum(o => Code.Twice(o.Id))", "Code.Twice(o.Id)"),
        ("c.Orders.Select(o => Code.Twice(o.Id)).Max()", "Code.Twice(o.Id)"),
        ("c.Orders.Select(o => Code.Shout(o.Sku)).Contains(\"a\")", "Code.Shout(o.Sku)"),
        ("c.Orders.Select(o => o.Id).Contains(Code.Twice(c.Id))", "Code.Twice(c.Id)"),
        ("c.Orders.GroupBy(o => o.Sku).Select(g => Code.Shout(g.Key)).ToList()", "Code.Shout(g.Key)"),
        ("ValueTuple.Create(c.Id, Code.Shout(c.Name))", "Code.Shout(c.Name)"),
    ];

    /// <summary>Values of the same query that run in the database, or before it.</summary>
    private static readonly string[] NoClientCode =
    [
        "c.Name.ToUpper().Trim()",
        "c.Name + \" \" + c.Count",
        "c.Name.Substring(0, 2).Contains(\"a\")",
        "c.Name.ToString()",
        "c.Moment.ToString()",
        "c.Closed.ToString()",
        "c.Name + c.At + c.Status",
        "Math.Round(c.Price, 2)",
        "c.At.AddDays(1).Date",
        "start.AddDays(c.Count)",
        "(c.At - DateTime.UnixEpoch).TotalDays",
        "c.Closed!.Value.Year",
        "c.Status == Status.Paid ? \"paid\" : c.Status.ToString()",
        "c.Orders.Count",
        "c.Orders.ToList().Count",
        "c.Orders.Where(o => o.Id > 1).ToList().Count",
        "c.Closed.GetValueOrDefault()",
        "c.Orders.Where(o => o.Total > 1).OrderBy(o => o.Id).Select(o => o.Sku).ToArray()",
        "c.Orders.Any(o => o.Sku.StartsWith(c.Name))",
        "c.Orders.OrderBy(o => o.Id).Select(o => new { o.Sku, o.Total }).FirstOrDefault()",
        "db.Orders.Count(o => o.CustomerId == c.Id)",
        "MicroFunctions.Like(c.Name, \"a%\")",
        "c.Orders.Select(o => o.Sku).Contains(c.Name)",
        "c.Orders.Select(o => o.Sku).Distinct().Count()",
        "c.Orders.GroupBy(o => o.Sku).Select(g => g.Key).ToList()",
        "c.Orders.ElementAt(0).Sku",
        "c.Region == null ? \"-\" : c.Region.Name",
        "c.Orders.FirstOrDefault() == null ? null : c.Name",
        "(c.Orders.Any() ? c.Orders.FirstOrDefault() : null) == null ? null : new { c.Name }",
        "(c.Flag ? new { c.Name } : null) != null",
        "c.Email == c.Email",
        "c.RegionId ?? 0",
        "(Status)c.Count",
        "(DateTimeOffset)c.At",
        "~c.Count % 2",

        // Evaluated once and sent as a parameter.
        "Code.Shout(\"a\")",
        "shout(\"a\")",
        "DateTime.Now.Ticks",
        "$\"{DateTime.Now:yyyy}\"",
        "names[1]",
        "list.Select(n => Code.Shout(n)).First()",
        "list.Where(n => Code.Shout(n) != \"\").Contains(c.Name)",
        "Code.Describe(db.Orders.Where(o => o.Id > 1))",

        // A method that returns a query runs before this query, which contains the returned one.
        "Big(db.Orders).Count(o => o.CustomerId == c.Id)",
        "Big(db.Orders.Where(o => o.Id > 1)).Where(o => o.CustomerId == c.Id).Select(o => o.Sku).ToList()",
        "Of(db, 5).Count()",

        // Membership tests.
        "list.Contains(c.Name)",
        "list.Any(n => n == c.Name)",
        "!list.All(n => n != c.Name)",
        "list.Any(n => n.Equals(c.Name))",
        "new[] { 1, 2 }.Contains(c.Id)",

        // Objects, collections and fields the model fills.
        "c",
        "c.Region",
        "c.Nick",
        "c.Created",
        "new Dto { Id = c.Id, Text = c.Name }",
        "new Row(c.Id, c.Name)",
        "new { c.Orders }",
        "new List<string> { c.Name, c.Nick }",
        "new[] { c.Id, c.Count }",
        "new List<Order>(c.Orders)",
        "new DateOnly(c.Count, 1, 1)",
        "c.Flag ? null : new Dto()",
        "c.Flag ? list : null",
        "(c.Flag ? null : list) ?? new List<string>()",
        "ValueTuple.Create(c.Id, c.Name)",
        "Tuple.Create(c.Id, c.Name)",
        "KeyValuePair.Create(c.Id, c.Name)",

        // Client code whose value is not read.
        "c.Orders.Select(o => Code.Shout(o.Sku)).Count()",
        "c.Orders.Select(o => Code.Shout(o.Sku)).ToList().Count",
        "c.Orders.Select(o => new { o.Id, N = Code.Shout(o.Sku) }).OrderBy(o => o.Id).First().Id",
        "new { c.Id, N = Code.Shout(c.Name) }.Id",
        "new Dto { Id = c.Id, Text = Code.Shout(c.Name) }.Id",
        "new Row(c.Id, Code.Shout(c.Name)).Id",
        "c.Orders.Select(o => new { o.Id, N = Code.Shout(o.Sku) }).FirstOrDefault() == null",
        "null != c.Orders.Select(o => new Dto { Id = o.Id, Text = Code.Shout(o.Sku) }).FirstOrDefault()",
        "(c.Flag ? new { N = Code.Shout(c.Name) } : null) == null",
        "Never ? Code.Shout(c.Name) : c.Name",
        "!Never ? c.Name : Code.Shout(c.Name)",
    ];

    /// <summary>Values of the same query that no setting allows, so the build does not suggest to allow them.</summary>
    private static readonly string[] Rejected =
    [
        "c.Orders.Where(o => o.Label == \"a\").Count()",
        "c.Orders.Where(o => Code.IsBig(o)).ToList()",
        "c.Orders.Select(o => Code.Shout(o.Sku)).Distinct().Count()",
        "c.Orders.Zip(c.Orders).Count()",
        "c.Name.ToList()",
        "Local(c.Orders).Select(o => o.Sku).ToList()",
        "Of(db, c.Id).ToList()",
        "Big(c.Orders.AsQueryable()).Count()",
        "Code.Describe(db.Orders.Where(o => o.CustomerId == c.Id))",
    ];

    /// <summary>Whole queries: how the parts of a projection flow through later operators, variables and query syntax.</summary>
    private static readonly (string Query, string? Reported)[] Queries =
    [
        ("from c in db.Customers select Code.Shout(c.Name)", "Code.Shout(c.Name)"),
        ("from c in db.Customers let n = Code.Shout(c.Name) where c.Id > 1 select new { c.Id, n }", "Code.Shout(c.Name)"),
        ("from c in db.Customers let n = Code.Shout(c.Name) let m = c.Count * 2 orderby c.Id select new { c.Id, N = n + m }", "Code.Shout(c.Name)"),
        ("from c in db.Customers let n = Code.Shout(c.Name) let m = c.Count * 2 select new { c.Id, m }", null),
        ("from c in db.Customers from o in c.Orders select Code.Shout(c.Name + o.Sku)", "Code.Shout(c.Name + o.Sku)"),
        ("from c in db.Customers join o in db.Orders on c.Id equals o.CustomerId select new { c.Id, T = Code.IsBig(o) }", "Code.IsBig(o)"),
        ("from c in db.Customers join o in db.Orders.Select(o => new { o.CustomerId, L = o.Label }) on c.Id equals o.CustomerId select new { c.Id, o.L }", "o.Label"),
        ("from c in db.Customers join o in db.Orders.Select(o => new { o.CustomerId, L = o.Label }) on c.Id equals o.CustomerId select c.Id", null),
        ("from c in db.Customers join o in Big(db.Orders.Where(o => o.Id > 1)) on c.Id equals o.CustomerId select new { c.Id, o.Sku }", null),
        ("from o in db.Orders group o by o.CustomerId into g select new { g.Key, N = Code.Twice(g.Count()) }", "Code.Twice(g.Count())"),
        ("from o in db.Orders group o by o.CustomerId into g select new { g.Key, N = g.Count() }", null),
        ("db.Customers.Select(c => Code.Shout(c.Name)).Take(5)", "Code.Shout(c.Name)"),
        ("db.Customers.Select(c => Code.Shout(c.Name)).TagWith(\"t\")", "Code.Shout(c.Name)"),
        ("db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }).Where(x => x.Id > 1).OrderBy(x => x.Id)", "Code.Shout(c.Name)"),
        ("db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }).Select(x => x.N)", "Code.Shout(c.Name)"),
        ("db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }).Select(x => x.Id)", null),
        ("db.Customers.Select(c => new { c, N = Code.Shout(c.Name) }).Select(x => new { x.c.Id, x.c.Name })", null),
        ("db.Customers.Select(c => new { c, N = new { A = c.Id, B = Code.Shout(c.Name) } }).Select(x => x.N.A)", null),
        ("db.Customers.Select(c => new { c, N = new { A = c.Id, B = Code.Shout(c.Name) } }).Select(x => x.N.B)", "Code.Shout(c.Name)"),
        ("db.Customers.Select(c => new Dto { Id = c.Id, Text = c.Name }).Select(d => d.Text)", null),
        ("db.Customers.Select(c => new Dto { Id = c.Id, Text = c.Name }).Select(d => d.Upper)", "d.Upper"),
        ("db.Customers.Select(c => new Customer { Id = c.Id, Extra = c.Name }).Select(x => x.Extra)", null),
        ("db.Customers.SelectMany(c => c.Orders, (c, o) => new { c.Id, L = o.Label })", "o.Label"),
        ("db.Customers.SelectMany(c => c.Orders.Select(o => new { o.Id, L = o.Label }), (c, o) => o.Id)", null),
        ("db.Customers.GroupBy(c => c.Count, (k, g) => Code.Twice(k))", "Code.Twice(k)"),
        ("db.Customers.Select(c => new { c.Count, N = Code.Shout(c.Name) }).GroupBy(x => x.Count).Select(g => g.Key)", null),
        ("db.Set<Customer>().Select(c => c.Display)", "c.Display"),

        // Variables.
        ("var q = db.Customers.Where(c => c.Id > 1); return q.Select(c => Code.Shout(c.Name));", "Code.Shout(c.Name)"),
        ("var q = db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }); return q;", "Code.Shout(c.Name)"),
        ("var q = db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }); return q.Where(x => x.Id > 1).Select(x => x.Id);", null),
        ("var q = db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }); q = q.Where(x => x.Id > 1); return q.Select(x => x.N);", "Code.Shout(c.Name)"),
        ("var q = db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }); q = q.Where(x => x.Id > 1); return q.Select(x => x.Id);", null),
        ("var q = db.Customers.Select(c => new Customer { Id = c.Id, Extra = c.Name }); var r = q.Where(x => x.Id > 1); return r.Select(x => x.Extra);", null),

        // Variables that ?:, ?? and switch give a value.
        ("var q = db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }); q = Some ? q.OrderByDescending(x => x.Id) : q.OrderBy(x => x.Id); return q.Select(x => x.Id);", null),
        ("var q = db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }); q = Some ? q.OrderByDescending(x => x.Id) : q.OrderBy(x => x.Id); return q.Select(x => x.N);", "Code.Shout(c.Name)"),
        ("var q = db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }); q = Some switch { true => q.OrderBy(x => x.Id), _ => q }; return q.Select(x => x.Id);", null),
        ("var q = db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }); return Some ? q.OrderByDescending(x => x.Id) : q;", "Code.Shout(c.Name)"),
        ("var q = db.Customers.Where(c => c.Id > 1); q = Some ? q.OrderByDescending(c => c.Id) : q; return q.Select(c => Code.Shout(c.Name));", "Code.Shout(c.Name)"),
        ("return (Some ? db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }) : null!).Select(x => x.Id);", null),
        ("return (Some ? db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }) : null!).Select(x => x.N);", "Code.Shout(c.Name)"),

        // Uses that read an unknown part of the results, or none.
        ("var q = db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }); if (q != null) { return q.Select(x => x.Id); } return db.Orders;", null),
        ("var q = db.Customers.Select(c => new Dto { Id = c.Id, Text = Code.Shout(c.Name) }); return Ids(q);", null),
        ("Ids(db.Customers.Select(c => new Dto { Id = c.Id, Text = Code.Shout(c.Name) }))", null),
        ("var q = db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }); return db.Orders.Join(q, o => o.CustomerId, x => x.Id, (o, x) => new { o.Sku, x.Id });", null),
        ("var q = db.Customers.Select(c => new { c.Id, N = Code.Shout(c.Name) }); return db.Orders.Where(o => q.Any(x => x.Id == o.CustomerId));", null),
    ];

    private static readonly DiagnosticAnalyzer[] Analyzer = [new ClientEvaluationAnalyzer()];

    [Fact]
    public async Task Client_code_is_reported_rejected_and_runs_when_allowed()
    {
        var results = await RunQueriesAsync(ClientCode.Select(c => InContext(c.Code)));
        Assert.Multiple([.. results.Zip(ClientCode, (result, expected) => (Action)(() =>
        {
            Assert.Equal([expected.Reported], result.Reported.Select(CodeOf));
            Assert.True(result.PostgreSql.IsRejected, $"{result.Code}: PostgreSQL {result.PostgreSql}");
            Assert.True(result.SqlServer.IsRejected, $"{result.Code}: SQL Server {result.SqlServer}");
            Assert.Empty(result.ReportedWhenAllowed);
        }))]);
    }

    [Fact]
    public async Task Code_that_runs_in_the_database_or_before_it_is_not_reported()
    {
        var results = await RunQueriesAsync(NoClientCode.Select(InContext));
        Assert.Multiple([.. results.Select(result => (Action)(() =>
        {
            Assert.True(result.Reported.Length == 0, $"{result.Code}: reported {string.Join(", ", result.Reported.Select(CodeOf))}");
            Assert.True(result.PostgreSql.Error is null, $"{result.Code}: PostgreSQL {result.PostgreSql}");
            Assert.True(result.SqlServer.Error is null, $"{result.Code}: SQL Server {result.SqlServer}");
        }))]);
    }

    [Fact]
    public async Task Code_that_nothing_allows_is_left_to_the_run_time()
    {
        var results = await RunQueriesAsync(Rejected.Select(InContext));
        Assert.Multiple([.. results.Select(result => (Action)(() =>
        {
            Assert.Empty(result.Reported.Select(CodeOf));
            Assert.NotNull(result.PostgreSql.Error);
            Assert.NotNull(result.PostgreSql.ErrorWhenAllowed);
            Assert.NotNull(result.SqlServer.Error);
            Assert.NotNull(result.SqlServer.ErrorWhenAllowed);
        }))]);
    }

    [Fact]
    public async Task Only_the_parts_of_a_projection_that_are_read_count()
    {
        var results = await RunQueriesAsync(Queries.Select(q => new QuerySource(q.Query, q.Query, q.Query.Replace("db.Customers", "db.Customers.AllowClientEvaluation()", StringComparison.Ordinal).Replace("in db.Orders group", "in db.Orders.AllowClientEvaluation() group", StringComparison.Ordinal).Replace("db.Set<Customer>()", "db.Set<Customer>().AllowClientEvaluation()", StringComparison.Ordinal))));
        Assert.Multiple([.. results.Zip(Queries, (result, expected) => (Action)(() =>
        {
            Assert.Equal(expected.Reported is null ? [] : [expected.Reported], result.Reported.Select(CodeOf));
            Assert.True(expected.Reported is null ? result.PostgreSql.Error is null : result.PostgreSql.IsRejected, $"{result.Code}: PostgreSQL {result.PostgreSql}");
            Assert.True(expected.Reported is null ? result.SqlServer.Error is null : result.SqlServer.IsRejected, $"{result.Code}: SQL Server {result.SqlServer}");
            Assert.Empty(result.ReportedWhenAllowed);
        }))]);
    }

    /// <summary>What only the run-time check finds: the analyzer cannot know it, or it fails with another error in any case.</summary>
    [Theory]
    [InlineData("db.Customers.Where(c => Code.Shout(c.Name) == \"a\")")] // a condition: an error even when client evaluation is allowed
    [InlineData("db.Customers.OrderBy(c => Code.Shout(c.Name))")]
    [InlineData("db.Customers.Select(c => c.Orders.Where(o => Code.IsBig(o)).ToList())")]
    [InlineData("db.Customers.Select(c => Code.Shout(c.Name)).Distinct()")]
    [InlineData("db.Customers.SelectMany(c => Code.Copy(c.Orders))")] // the result of a method is not rows
    [InlineData("from c in db.Customers from o in Code.Copy(c.Orders) select o.Sku")]
    [InlineData("Unknown(db).Select(c => Code.Shout(c.Name))")] // not surely an EF Micro query
    [InlineData("new List<Customer>().AsQueryable().Select(c => Code.Shout(c.Name))")]
    public async Task Not_reported(string query) => Assert.Empty(await Analyze(query));

    [Theory]
    [InlineData("db.Customers.AllowClientEvaluation().Select(c => Code.Shout(c.Name))")]
    [InlineData("db.Customers.Select(c => Code.Shout(c.Name)).AllowClientEvaluation()")]
    [InlineData("db.Customers.Select(c => c.Orders.AsQueryable().AllowClientEvaluation().Select(o => o.Label).ToList())")]
    [InlineData("from c in db.Customers.AllowClientEvaluation() let n = Code.Shout(c.Name) select n")]
    [InlineData("Page(db.Customers.Select(c => Code.Shout(c.Name))).AllowClientEvaluation()")]
    [InlineData("var q = db.Customers.AllowClientEvaluation(); return q.Select(c => Code.Shout(c.Name));")]
    [InlineData("var q = db.Customers.Select(c => Code.Shout(c.Name)); return q.AllowClientEvaluation();")]
    [InlineData("var q = db.Customers.Select(c => Code.Shout(c.Name)); q = q.Take(5).AllowClientEvaluation(); return q;")]
    [InlineData("var q = db.Customers.Select(c => Code.Shout(c.Name)); var r = q.Take(5); return r.AllowClientEvaluation();")]
    [InlineData("(db.Orders.Any() ? db.Customers.Select(c => Code.Shout(c.Name)) : db.Customers.Select(c => c.Name)).AllowClientEvaluation()")]
    [InlineData("var q = db.Orders.Any() ? db.Customers.Select(c => Code.Shout(c.Name)) : db.Customers.Select(c => c.Name); return q.AllowClientEvaluation();")]
    public async Task A_query_that_allows_client_evaluation_is_not_reported(string query) => Assert.Empty(await Analyze(query));

    /// <summary>Uses of a query that surely run it with all it projects.</summary>
    [Theory]
    [InlineData("foreach (var name in db.Customers.Select(c => Code.Shout(c.Name))) { } return null!;")]
    [InlineData("var q = db.Customers.Select(c => Code.Shout(c.Name)); foreach (var name in q) { } return null!;")]
    [InlineData("var q = db.Customers.Select(c => Code.Shout(c.Name)); _ = q.ToList().Count; return null!;")]
    [InlineData("var q = db.Customers.Select(c => Code.Shout(c.Name)); _ = q.ToListAsync(); return null!;")]
    [InlineData("_ = string.Join(\",\", db.Customers.Select(c => Code.Shout(c.Name))); return null!;")]
    [InlineData("var q = db.Customers.Select(c => Code.Shout(c.Name)); _ = new List<string>(q); return null!;")]
    [InlineData("List<string> names = [.. db.Customers.Select(c => Code.Shout(c.Name))]; return null!;")]
    [InlineData("var q = db.Customers.Select(c => Code.Shout(c.Name)); string[] names = [\"\", .. q]; return null!;")]
    [InlineData("Func<IQueryable<string>> f = () => db.Customers.Select(c => Code.Shout(c.Name)); return f();")]
    [InlineData("return F(null); IQueryable<string> F(IQueryable<string>? q) { q = db.Customers.Select(c => Code.Shout(c.Name)); return q; }")]
    [InlineData("IQueryable<string>? q = null; q ??= db.Customers.Select(c => Code.Shout(c.Name)); return q;")]
    public async Task A_query_that_runs_with_all_its_results_is_reported(string query)
        => Assert.Equal("Code.Shout(c.Name)", CodeOf(Assert.Single(await Analyze(query))));

    [Theory]
    [InlineData("db.Orders.Where(filter)", "Where", "db.Orders.Where(filter)")]
    [InlineData("db.Orders.Where(Code.IsBig)", "Where", "db.Orders.Where(Code.IsBig)")]
    [InlineData("db.Orders.Where(o => o.Id > 1).Where(filter).ToList()", "Where", "db.Orders.Where(o => o.Id > 1).Where(filter)")]
    [InlineData("new[] { db.Orders.Count(filter) }", "Count", "db.Orders.Count(filter)")]
    public async Task A_delegate_instead_of_an_expression_runs_the_query_on_the_client(string query, string location, string code)
    {
        var diagnostic = Assert.Single(await Analyze(query, "System.Collections.IEnumerable"));
        Assert.Equal("EFM1012", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(location, CodeOf(diagnostic));
        Assert.StartsWith($"'{code}' runs on the client, over all the rows of the query: its argument is a delegate", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("db.Orders.AsEnumerable().Where(filter)")]
    [InlineData("db.Orders.ToList().Where(filter)")]
    [InlineData("db.Orders.AllowClientEvaluation().Where(filter)")]
    [InlineData("db.Orders.ToDictionary(o => o.Id, o => o.Label)")]
    [InlineData("db.Orders.ToLookup(o => o.Id)")]
    [InlineData("db.Orders.Where(expression)")]
    [InlineData("new List<Order>().AsQueryable().Where(filter)")]
    public async Task Loading_the_rows_on_purpose_is_not_reported(string query) => Assert.Empty(await Analyze(query, "System.Collections.IEnumerable"));

    [Fact]
    public async Task The_message_names_the_code_and_the_ways_out()
    {
        var diagnostic = Assert.Single(await Analyze("db.Customers.Select(c => Code\n        .Shout(c.Name))"));

        Assert.Equal("EFM1012", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "'Code .Shout(c.Name)' has no SQL translation, so it could only run on the client, for every row the query returns. "
            + "Compute it from the loaded rows (ToListAsync(), then LINQ to Objects), or call AllowClientEvaluation() on the query to allow it (QRY-8).",
            diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("true", DiagnosticSeverity.Warning)]
    [InlineData("True", DiagnosticSeverity.Warning)]
    [InlineData("false", DiagnosticSeverity.Error)]
    [InlineData("", DiagnosticSeverity.Error)]
    public async Task The_project_property_makes_it_a_warning(string value, DiagnosticSeverity severity)
    {
        var properties = new Dictionary<string, string> { ["EfMicroAllowClientEvaluation"] = value };

        Assert.Equal(severity, Assert.Single(await GeneratorHarness.AnalyzeAsync(Source("db.Customers.Select(c => Code.Shout(c.Name))", "IQueryable"), properties, Analyzer)).Severity);
        Assert.Equal(severity, Assert.Single(await GeneratorHarness.AnalyzeAsync(Source("db.Orders.Where(filter)", "System.Collections.IEnumerable"), properties, Analyzer)).Severity);
    }

    [Fact]
    public async Task A_pragma_turns_the_build_check_off()
        => Assert.DoesNotContain(await Analyze("\n#pragma warning disable EFM1012\n        db.Customers.Select(c => Code.Shout(c.Name))\n#pragma warning restore EFM1012\n        "), d => !d.IsSuppressed);

    [Fact]
    public async Task Every_place_is_reported_once()
    {
        var diagnostics = await Analyze("var q = db.Customers.Select(c => new { A = Code.Shout(c.Name), B = c.Display, C = c.Orders.Select(o => o.Label).ToList() }); _ = q.Count(); _ = q.Take(1).ToList(); return q;");

        Assert.Equal(["Code.Shout(c.Name)", "c.Display", "o.Label"], diagnostics.Select(CodeOf));
    }

    private static QuerySource InContext(string code)
    {
        const string locals = "Func<string, string> shout = Code.Shout; var names = new Dictionary<int, string> { [1] = \"a\" }; var list = new List<string> { \"a\", \"b\" }; var start = DateTime.UnixEpoch; ";
        return new QuerySource(
            code,
            $"{locals}return db.Customers.Select(c => new {{ V = {code} }});",
            $"{locals}return db.Customers.AllowClientEvaluation().Select(c => new {{ V = {code} }});");
    }

    private static async Task<IReadOnlyList<Diagnostic>> Analyze(string query, string type = "IQueryable") => await GeneratorHarness.AnalyzeAsync(Source(query, type), Analyzer);

    private static string Source(string query, string type)
        => Model + $$"""
        public static class Queries
        {
            public static IQueryable<Customer> Unknown(Db db) => db.Customers;
            public static IQueryable<T> Page<T>(IQueryable<T> query) => query.Take(10);
            public static {{type}} Run(Db db, Func<Order, bool> filter, Expression<Func<Order, bool>> expression)
            {
                {{(query.Contains("return ", StringComparison.Ordinal) ? query : $"return {query};")}}
            }
        }
        """;

    /// <summary>The code a diagnostic points at.</summary>
    private static string CodeOf(Diagnostic diagnostic) => diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
