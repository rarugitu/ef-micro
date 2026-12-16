using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Rarugitu.EfMicro.Generator.Analyzers;

namespace Rarugitu.EfMicro.Generator.Tests;

/// <summary>Positive and negative cases for every EF Micro diagnostic (DIA-3).</summary>
public sealed class AnalyzerTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.ComponentModel.DataAnnotations;
        using System.ComponentModel.DataAnnotations.Schema;
        using System.Linq;
        using System.Threading.Tasks;
        using Rarugitu.EfMicro;

        """;

    private static readonly DiagnosticAnalyzer[] All = [new ModelAnalyzer(), new QueryAnalyzer(), new ConfigurationAnalyzer()];

    private static async Task<ImmutableArray<Diagnostic>> Analyze(string source) => await GeneratorHarness.AnalyzeAsync(Usings + source, All);

    private static async Task AssertIds(string source, params string[] expected)
    {
        var diagnostics = await Analyze(source);
        Assert.Equal(expected, diagnostics.Select(d => d.Id));
    }

    private static string Context(string sets, string onModelCreating = "") => $$"""
        public sealed class Db : MicroContext
        {
            {{sets}}
            protected override void OnModelCreating(ModelBuilder modelBuilder)
            {
                {{onModelCreating}}
            }
        }
        """;

    // ------------------------------------------------------------------ EFM1001

    [Fact]
    public async Task EFM1001_entity_without_key()
    {
        var diagnostics = await Analyze(Context("public MicroSet<Thing> Things { get; set; } = null!;") + "public class Thing { public string Name { get; set; } = \"\"; }");
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("EFM1001", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("'Thing' has no primary key", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.EndsWith("docs/diagnostics.md#efm1001", diagnostic.Descriptor.HelpLinkUri, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public class Thing { public int Id { get; set; } }", "")]
    [InlineData("public class Thing { public int ThingId { get; set; } }", "")]
    [InlineData("public class Thing { [Key] public int Code { get; set; } }", "")]
    [InlineData("[Keyless] public class Thing { public int Code { get; set; } }", "")]
    [InlineData("[PrimaryKey(nameof(A), nameof(B))] public class Thing { public int A { get; set; } public int B { get; set; } }", "")]
    [InlineData("public class Thing { public int Code { get; set; } }", "modelBuilder.Entity<Thing>().HasNoKey();")]
    [InlineData("public class Thing { public int Code { get; set; } }", "modelBuilder.Entity<Thing>(b => b.HasKey(t => t.Code));")]
    [InlineData("public class Thing { public int Code { get; set; } } class ThingConfiguration : IEntityTypeConfiguration<Thing> { public void Configure(EntityTypeBuilder<Thing> b) => b.HasKey(t => t.Code); }", "")]
    public async Task EFM1001_not_reported_when_a_key_or_keyless_is_configured(string entity, string onModelCreating)
        => await AssertIds(Context("public MicroSet<Thing> Things { get; set; } = null!;", onModelCreating) + entity);

    // ------------------------------------------------------------------ EFM1002

    [Fact]
    public async Task EFM1002_reference_navigation_without_foreign_key()
    {
        var diagnostics = await Analyze(Context("public MicroSet<Customer> Customers => Set<Customer>(); public MicroSet<Order> Orders => Set<Order>();") + """
            public class Customer { public int Id { get; set; } public List<Order> Orders { get; set; } = []; }
            public class Order { public int Id { get; set; } public Customer? Customer { get; set; } }
            """);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("EFM1002", diagnostic.Id);
        Assert.Contains("add 'CustomerId' to 'Order'", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EFM1002_collection_navigation_without_inverse_or_foreign_key()
    {
        var diagnostics = await Analyze(Context("public MicroSet<Blog> Blogs => Set<Blog>(); public MicroSet<Post> Posts => Set<Post>();") + """
            public class Blog { public int Id { get; set; } public List<Post> Posts { get; set; } = []; }
            public class Post { public int Id { get; set; } public int AuthorId { get; set; } }
            """);
        Assert.Equal("EFM1002", Assert.Single(diagnostics).Id);
    }

    [Theory]
    [InlineData("public class Order { public int Id { get; set; } public int CustomerId { get; set; } public Customer? Customer { get; set; } }", "")]
    [InlineData("public class Order { public int Id { get; set; } public int BuyerRef { get; set; } [ForeignKey(nameof(BuyerRef))] public Customer? Customer { get; set; } }", "")]
    [InlineData("public class Order { public int Id { get; set; } [ForeignKey(nameof(Customer))] public int BuyerRef { get; set; } public Customer? Customer { get; set; } }", "")]
    [InlineData("public class Order { public int Id { get; set; } public int BuyerRef { get; set; } public Customer? Customer { get; set; } }", "modelBuilder.Entity<Order>().HasOne(o => o.Customer).WithMany(c => c.Orders).HasForeignKey(o => o.BuyerRef);")]
    [InlineData("public class Order { public int Id { get; set; } public int CustomerId { get; set; } [NotMapped] public Customer? Buyer { get; set; } }", "")]
    public async Task EFM1002_not_reported_with_an_explicit_foreign_key(string order, string onModelCreating)
        => await AssertIds(
            Context("public MicroSet<Customer> Customers => Set<Customer>(); public MicroSet<Order> Orders => Set<Order>();", onModelCreating)
            + "public class Customer { public int Id { get; set; } public List<Order> Orders { get; set; } = []; }\n" + order);

    // ------------------------------------------------------------------ EFM1003

    [Fact]
    public async Task EFM1003_concurrency_check_on_a_business_column()
    {
        var diagnostics = await Analyze(Context("public MicroSet<Item> Items => Set<Item>();") + "public class Item { public int Id { get; set; } [ConcurrencyCheck] public string Name { get; set; } = \"\"; }");
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("EFM1003", diagnostic.Id);
        Assert.Contains("'Item.Name' is an ordinary column of type 'string'", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EFM1003_fluent_concurrency_token_on_a_business_column()
    {
        var diagnostics = await Analyze(
            Context("public MicroSet<Item> Items => Set<Item>();", "modelBuilder.Entity<Item>().Property(i => i.Price).IsConcurrencyToken();")
            + "public class Item { public int Id { get; set; } public decimal Price { get; set; } }");
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("EFM1003", diagnostic.Id);
        Assert.Contains("'Item.Price'", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public class Item { public int Id { get; set; } [ConcurrencyCheck] public int Version { get; set; } }", "")]
    [InlineData("public class Item { public int Id { get; set; } [ConcurrencyCheck] public long Version { get; set; } }", "")]
    [InlineData("public class Item { public int Id { get; set; } [Timestamp] public byte[] RowVersion { get; set; } = []; }", "")]
    [InlineData("public class Item { public int Id { get; set; } [ConcurrencyCheck, Timestamp] public byte[] RowVersion { get; set; } = []; }", "")]
    [InlineData("public class Item { public int Id { get; set; } [ConcurrencyCheck, DatabaseGenerated(DatabaseGeneratedOption.Computed)] public byte[] RowVersion { get; set; } = []; }", "")]
    [InlineData("public class Item { public int Id { get; set; } public int Version { get; set; } }", "modelBuilder.Entity<Item>().Property(i => i.Version).IsConcurrencyToken();")]
    [InlineData("public class Item { public int Id { get; set; } public byte[] Stamp { get; set; } = []; }", "modelBuilder.Entity<Item>().Property(i => i.Stamp).IsRowVersion().IsConcurrencyToken();")]
    [InlineData("public class Item { public int Id { get; set; } public string Name { get; set; } = \"\"; }", "modelBuilder.Entity<Item>().Property(i => i.Name).IsConcurrencyToken(false);")]
    public async Task EFM1003_not_reported_for_supported_tokens(string entity, string onModelCreating)
        => await AssertIds(Context("public MicroSet<Item> Items => Set<Item>();", onModelCreating) + entity);

    // ------------------------------------------------------------------ EFM1004

    private const string IncludeModel = """
        public class Customer { public int Id { get; set; } public List<Order> Orders { get; set; } = []; public List<Note> Notes { get; set; } = []; public Region? Region { get; set; } public int? RegionId { get; set; } }
        public class Order { public int Id { get; set; } public int CustomerId { get; set; } public List<Line> Lines { get; set; } = []; }
        public class Line { public int Id { get; set; } public int OrderId { get; set; } }
        public class Note { public int Id { get; set; } public int CustomerId { get; set; } }
        public class Region { public int Id { get; set; } }
        """;

    private static string Query(string query) => Context("public MicroSet<Customer> Customers => Set<Customer>();") + IncludeModel + $$"""
        public static class Queries
        {
            public static Task<List<Customer>> Run(Db db) => {{query}}.ToListAsync();
        }
        """;

    [Theory]
    [InlineData("db.Customers.Include(c => c.Orders).Include(c => c.Notes)")]
    [InlineData("db.Customers.Include(c => c.Orders).ThenInclude(o => o.Lines)")]
    [InlineData("db.Customers.Where(c => c.Id > 0).Include(c => c.Orders).OrderBy(c => c.Id).Include(c => c.Notes)")]
    public async Task EFM1004_multiple_collection_includes(string query)
    {
        var diagnostic = Assert.Single(await Analyze(Query(query)));
        Assert.Equal("EFM1004", diagnostic.Id);
        Assert.Contains("includes 2 collection navigations", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("db.Customers.Include(c => c.Orders)")]
    [InlineData("db.Customers.Include(c => c.Orders).Include(c => c.Region)")]
    [InlineData("db.Customers.Include(c => c.Orders).Include(c => c.Notes).AsSplitQuery()")]
    [InlineData("db.Customers.AsSplitQuery().Include(c => c.Orders).ThenInclude(o => o.Lines)")]
    [InlineData("db.Customers.Include(c => c.Orders).Include(c => c.Notes).AsSingleQuery()")]
    [InlineData("db.Customers.Include(c => c.Orders).Include(c => c.Orders)")]
    public async Task EFM1004_not_reported(string query) => await AssertIds(Query(query));

    // ------------------------------------------------------------------ EFM1005

    [Theory]
    [InlineData("public static bool Direct() => MicroFunctions.Like(\"abc\", \"a%\");")]
    [InlineData("public static Func<string, bool> Delegate() => s => MicroFunctions.Like(s, \"a%\");")]
    [InlineData("public static IEnumerable<Item> InMemory(List<Item> items) => items.Where(i => MicroFunctions.Like(i.Name, \"a%\"));")]
    public async Task EFM1005_like_outside_a_query(string member)
    {
        var diagnostic = Assert.Single(await Analyze(Context("public MicroSet<Item> Items => Set<Item>();") + "public class Item { public int Id { get; set; } public string Name { get; set; } = \"\"; }\npublic static class Calls { " + member + " }"));
        Assert.Equal("EFM1005", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
    }

    [Theory]
    [InlineData("public static IQueryable<Item> Query(Db db) => db.Items.Where(i => MicroFunctions.Like(i.Name, \"a%\"));")]
    [InlineData("public static IQueryable<Item> Syntax(Db db) => from i in db.Items where MicroFunctions.Like(i.Name, \"a%\", \"\\\\\") select i;")]
    [InlineData("public static System.Linq.Expressions.Expression<Func<Item, bool>> Filter() => i => MicroFunctions.Like(i.Name, \"a%\");")]
    public async Task EFM1005_not_reported_inside_expression_trees(string member)
        => await AssertIds(Context("public MicroSet<Item> Items => Set<Item>();") + "public class Item { public int Id { get; set; } public string Name { get; set; } = \"\"; }\npublic static class Calls { " + member + " }");

    // ------------------------------------------------------------------ EFM1006

    [Fact]
    public async Task EFM1006_several_key_attributes()
    {
        var diagnostic = Assert.Single(await Analyze(Context("public MicroSet<Link> Links => Set<Link>();") + "public class Link { [Key] public int A { get; set; } [Key] public int B { get; set; } }"));
        Assert.Equal("EFM1006", diagnostic.Id);
        Assert.Contains("(A, B)", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EFM1006_not_reported_with_primary_key_attribute()
        => await AssertIds(Context("public MicroSet<Link> Links => Set<Link>();") + "[PrimaryKey(nameof(A), nameof(B))] public class Link { [Key] public int A { get; set; } [Key] public int B { get; set; } }");

    // ------------------------------------------------------------------ EFM1007

    [Theory]
    [InlineData("public static class Holder { private sealed class ItemConfiguration : IEntityTypeConfiguration<Item> { public void Configure(EntityTypeBuilder<Item> b) { } } }", "not accessible")]
    [InlineData("public sealed class ItemConfiguration(string table) : IEntityTypeConfiguration<Item> { public void Configure(EntityTypeBuilder<Item> b) => b.ToTable(table); }", "no parameterless constructor")]
    [InlineData("public sealed class ItemConfiguration<T> : IEntityTypeConfiguration<Item> { public void Configure(EntityTypeBuilder<Item> b) { } }", "generic")]
    public async Task EFM1007_configuration_cannot_be_applied(string configuration, string reason)
    {
        var diagnostic = Assert.Single(await Analyze(Context("public MicroSet<Item> Items => Set<Item>();") + "public class Item { public int Id { get; set; } }\n" + configuration));
        Assert.Equal("EFM1007", diagnostic.Id);
        Assert.Contains(reason, diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("internal sealed class ItemConfiguration : IEntityTypeConfiguration<Item> { public void Configure(EntityTypeBuilder<Item> b) { } }")]
    [InlineData("public abstract class BaseConfiguration<T> : IEntityTypeConfiguration<T> where T : class { public abstract void Configure(EntityTypeBuilder<T> b); }")]
    [InlineData("internal sealed class ItemConfiguration : IEntityTypeConfiguration<Item> { private ItemConfiguration() { } public void Configure(EntityTypeBuilder<Item> b) { } }")]
    public async Task EFM1007_not_reported_for_applicable_configurations(string configuration)
        => await AssertIds(Context("public MicroSet<Item> Items => Set<Item>();") + "public class Item { public int Id { get; set; } }\n" + configuration);

    // ------------------------------------------------------------------ EFM1008

    [Fact]
    public async Task EFM1008_many_to_many_without_join_entity()
    {
        var diagnostic = Assert.Single(await Analyze(Context("public MicroSet<Course> Courses => Set<Course>(); public MicroSet<Student> Students => Set<Student>();") + """
            public class Course { public int Id { get; set; } public List<Student> Students { get; set; } = []; }
            public class Student { public int Id { get; set; } public List<Course> Courses { get; set; } = []; }
            """));
        Assert.Equal("EFM1008", diagnostic.Id);
        Assert.Contains("'Course.Students' and 'Student.Courses'", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EFM1008_not_reported_with_a_join_entity()
        => await AssertIds(Context("public MicroSet<Course> Courses => Set<Course>(); public MicroSet<Student> Students => Set<Student>(); public MicroSet<Enrollment> Enrollments => Set<Enrollment>();") + """
            public class Course { public int Id { get; set; } public List<Enrollment> Enrollments { get; set; } = []; }
            public class Student { public int Id { get; set; } public List<Enrollment> Enrollments { get; set; } = []; }
            [PrimaryKey(nameof(CourseId), nameof(StudentId))]
            public class Enrollment { public int CourseId { get; set; } public Course? Course { get; set; } public int StudentId { get; set; } public Student? Student { get; set; } }
            """);

    [Fact]
    public async Task Realistic_model_has_no_diagnostics()
        => await AssertIds(TestSources.Contexts.Replace("using Rarugitu.EfMicro;", string.Empty, StringComparison.Ordinal) + "\n" + TestSources.Domain.Replace("using System.Collections.Generic;", string.Empty, StringComparison.Ordinal).Replace("using System.ComponentModel.DataAnnotations.Schema;", string.Empty, StringComparison.Ordinal));
}
