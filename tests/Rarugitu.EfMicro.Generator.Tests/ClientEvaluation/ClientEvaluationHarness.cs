using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Rarugitu.EfMicro.Generator.Analyzers;

namespace Rarugitu.EfMicro.Generator.Tests.ClientEvaluation;

/// <summary>Analyzes and runs the same queries, so that tests can compare EFM1012 with the run-time check (QRY-8).</summary>
internal static class ClientEvaluationHarness
{
    public const string Model = """
        using System;
        using System.Collections.Generic;
        using System.ComponentModel.DataAnnotations.Schema;
        using System.Linq;
        using System.Linq.Expressions;
        using System.Threading.Tasks;
        using Rarugitu.EfMicro;

        public enum Status { New, Paid }

        public class Customer
        {
            private string _nick = "";
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public int Count { get; set; }
            public long Long { get; set; }
            public short Short { get; set; }
            public double Double { get; set; }
            public float Float { get; set; }
            public decimal Price { get; set; }
            public bool Flag { get; set; }
            public char Letter { get; set; }
            public Guid Key { get; set; }
            public DateTime At { get; set; }
            public DateTime? Closed { get; set; }
            public DateTimeOffset Moment { get; set; }
            public DateOnly Day { get; set; }
            public TimeOnly Time { get; set; }
            public TimeSpan Took { get; set; }
            public Status Status { get; set; }
            public byte[] Data { get; set; } = [];
            public int? RegionId { get; set; }
            public Region? Region { get; set; }
            public List<Order> Orders { get; set; } = [];
            public string Nick => _nick;
            public string Created { get; } = "";
            public string Display => Name + "!";
            [NotMapped] public string Extra { get; set; } = "";
            public Email Email { get; set; } = new("");
        }

        public class Order
        {
            public int Id { get; set; }
            public string Sku { get; set; } = "";
            public decimal Total { get; set; }
            public int CustomerId { get; set; }
            public string Label => Sku + "!";
        }

        public class Region { public int Id { get; set; } public string Name { get; set; } = ""; public string Title => Name + "!"; }

        public class Dto { public int Id { get; set; } public string? Text { get; set; } public string Upper => Text + "!"; }

        public record Row(int Id, string Text);

        public readonly record struct Money(decimal Amount)
        {
            public static explicit operator Money(decimal amount) => new(amount);
            public static explicit operator decimal(Money money) => money.Amount;
        }

        public sealed class Db(MicroContextOptions<Db> options) : MicroContext(options)
        {
            public MicroSet<Customer> Customers => Set<Customer>();
            public MicroSet<Order> Orders => Set<Order>();
            protected override void OnModelCreating(ModelBuilder model) => model.Entity<Customer>().Property(c => c.Email).HasConversion(e => e.Value, v => new Email(v));
        }

        public sealed record Email(string Value) { public string Domain => Value.Split('@')[1]; }

        public static class Code
        {
            public static string Shout(string? text) => text + "!";
            public static int Twice(int value) => value * 2;
            public static string Describe(object? value) => value + "!";
            public static bool IsBig(Order order) => order.Total > 1;
            public static List<Order> Copy(List<Order> orders) => [.. orders];
        }

        """;

    /// <summary>Methods the queries can call, in the class that declares them.</summary>
    public const string Methods = """
            private const bool Never = false;
            private static bool Some => DateTime.Now.Year > 2000;
            private static IQueryable<Order> Big(IQueryable<Order> orders) => orders.Where(o => o.Total > 100);
            private static IQueryable<Order> Of(Db db, int customer) => db.Orders.Where(o => o.CustomerId == customer);
            private static IQueryable<int> Ids(IQueryable<Dto> query) => query.Select(d => d.Id);
            private static List<Order> Local(List<Order> orders) => orders;
        """;

    /// <summary>Runs <c>db.Customers.Select(c =&gt; new { V = code })</c> for each code.</summary>
    public static Task<IReadOnlyList<Result>> RunAsync(IEnumerable<string> codes)
        => RunQueriesAsync(codes.Select(c => new QuerySource(c, $"db.Customers.Select(c => new {{ V = {c} }})", $"db.Customers.AllowClientEvaluation().Select(c => new {{ V = {c} }})")));

    /// <summary>Analyzes each query, and asks both providers for its SQL: as written, and with client evaluation allowed.</summary>
    public static async Task<IReadOnlyList<Result>> RunQueriesAsync(IEnumerable<QuerySource> queries)
    {
        var list = queries.ToList();
        var source = new StringBuilder(Model).AppendLine("public static class Queries").AppendLine("{").AppendLine(Methods);
        var firstLine = source.ToString().Count(c => c == '\n');
        for (var i = 0; i < list.Count; i++)
        {
            source.AppendLine($"    public static IQueryable Q{i}(Db db) {{ {Method(list[i].Text)} }}");
        }

        for (var i = 0; i < list.Count; i++)
        {
            source.AppendLine($"    public static IQueryable A{i}(Db db) {{ {Method(list[i].Allowed)} }}");
        }

        source.AppendLine("}");
        var text = source.ToString();
        var diagnostics = await GeneratorHarness.AnalyzeAsync(text, new ClientEvaluationAnalyzer());
        var reported = diagnostics.ToLookup(d => d.Location.GetLineSpan().StartLinePosition.Line - firstLine);
        Assert.DoesNotContain(reported, r => r.Key < 0);

        var assembly = GeneratorHarness.CompileAndLoad(text);
        using var postgreSql = Create(assembly, "UseNpgsql");
        using var sqlServer = Create(assembly, "UseSqlServer");
        var type = assembly.GetType("Queries")!;
        return
        [
            .. list.Select((q, i) => new Result(
                q.Name,
                [.. reported[i]],
                [.. reported[list.Count + i]],
                new Outcome(Error(type, "Q" + i, postgreSql), Error(type, "A" + i, postgreSql)),
                new Outcome(Error(type, "Q" + i, sqlServer), Error(type, "A" + i, sqlServer)))),
        ];
    }

    private static string Method(string query) => query.Contains("return ", StringComparison.Ordinal) ? query : $"return {query};";

    private static MicroContext Create(Assembly assembly, string use)
    {
        var context = assembly.GetType("Db")!;
        var builder = (MicroContextOptionsBuilder)Activator.CreateInstance(typeof(MicroContextOptionsBuilder<>).MakeGenericType(context))!;
        _ = use == "UseNpgsql" ? builder.UseNpgsql("Host=unused") : builder.UseSqlServer("Server=unused");
        return (MicroContext)Activator.CreateInstance(context, builder.Options)!;
    }

    private static string? Error(Type queries, string method, MicroContext context)
    {
        try
        {
            ((IQueryable)queries.GetMethod(method)!.Invoke(null, [context])!).ToQueryString();
            return null;
        }
        catch (Exception e)
        {
            return (e is TargetInvocationException { InnerException: { } inner } ? inner : e).Message;
        }
    }

    /// <param name="Name">What the test shows.</param>
    /// <param name="Text">An expression, or statements with a return.</param>
    /// <param name="Allowed">The same query with <c>AllowClientEvaluation()</c>.</param>
    public sealed record QuerySource(string Name, string Text, string Allowed);

    public sealed record Result(string Code, Diagnostic[] Reported, Diagnostic[] ReportedWhenAllowed, Outcome PostgreSql, Outcome SqlServer)
    {
        public bool IsReported => Reported.Length > 0;
    }

    /// <param name="Error">The error of the query, or <see langword="null"/>.</param>
    /// <param name="ErrorWhenAllowed">Its error when client evaluation is allowed, or <see langword="null"/>.</param>
    public sealed record Outcome(string? Error, string? ErrorWhenAllowed)
    {
        /// <summary>The query needs client code: it is rejected, and runs when that is allowed.</summary>
        public bool IsRejected => Error is not null && Error.Contains("nothing allows that here", StringComparison.Ordinal) && ErrorWhenAllowed is null;

        public override string ToString() => Error is null ? "translates it" : IsRejected ? "needs client code" : $"fails ({ErrorWhenAllowed ?? Error})";
    }
}
