using System.Linq.Expressions;
using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Fixes.Infra;

#pragma warning disable EFM1012 // deliberate: these queries show the check at run time

/// <summary>
/// QRY-8: client code in a delegate that the projection creates (<c>new Lazy&lt;string&gt;(() => F(x.Name))</c>) needs
/// permission like client code next to it.
/// </summary>
public sealed class InfraClientDelegateTests
{
    private const string Allow = "AllowClientEvaluation()";

    [Fact]
    public void A_delegate_that_computes_with_a_row_needs_permission()
    {
        using var db = LibraryContexts.Npgsql();

        Check(db, a => new Lazy<string>(() => Shout(a.Name)), "'Shout(Entity<Author>.Name)'");
        Check(db, a => new { a.Id, Text = (Func<string>)(() => Shout(a.Name)) }, "'Shout(Entity<Author>.Name)'");
        Check(db, a => new Holder { Run = () => Shout(a.Name) + "?" }, "'(Shout(Entity<Author>.Name) + '?')'");
        Check(db, a => new Holder { Transform = s => s + Shout(a.Name) }, "(s + Shout(Entity<Author>.Name))");
    }

    [Fact]
    public void The_call_that_takes_the_delegate_is_named_instead_of_its_code()
    {
        using var db = LibraryContexts.Npgsql();

        var error = Assert.Throws<InvalidOperationException>(() => db.Authors.Select(a => Run(() => Shout(a.Name))).ToQueryString());

        Assert.Contains("'Run(", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("The same applies", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_delegate_that_computes_nothing_with_a_row_needs_none()
    {
        using var db = LibraryContexts.Npgsql();

        Assert.StartsWith("SELECT", db.Authors.Select(a => new Lazy<string>(() => a.Name)).ToQueryString(), StringComparison.Ordinal);
        Assert.StartsWith("SELECT", db.Authors.Select(a => new Holder { Name = a.Name, Transform = s => Shout(s) }).ToQueryString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_delegate_cannot_read_a_navigation_that_is_not_loaded()
    {
        using var db = LibraryContexts.Npgsql();
        var authors = db.Authors.AllowClientEvaluation();

        var list = Assert.Throws<InvalidOperationException>(() => authors.Select(a => new Lazy<int>(() => a.Books.Count)).ToQueryString());
        var reference = Assert.Throws<InvalidOperationException>(() => db.Books.Select(b => new Lazy<Author>(() => b.Author!)).ToQueryString());

        Assert.Contains("the navigation 'Books', which is not loaded. Load it with Include", list.Message, StringComparison.Ordinal);
        Assert.Contains("the navigation 'Author', which is not loaded. Load it with Include", reference.Message, StringComparison.Ordinal);
        Assert.Contains("\"Books\"", authors.Include(a => a.Books).Select(a => new Lazy<int>(() => a.Books.Count)).ToQueryString(), StringComparison.Ordinal);
    }

    private static void Check<T>(LibraryContext db, Expression<Func<Author, T>> projection, string code)
    {
        var error = Assert.Throws<InvalidOperationException>(() => db.Authors.Select(projection).ToQueryString());

        Assert.Contains(code, error.Message, StringComparison.Ordinal);
        Assert.Contains(Allow, error.Message, StringComparison.Ordinal);
        Assert.StartsWith("SELECT", db.Authors.AllowClientEvaluation().Select(projection).ToQueryString(), StringComparison.Ordinal);
    }

    private static string Shout(string text) => text + "!";

    private static string Run(Func<string> run) => run();

    private sealed class Holder
    {
        public string? Name { get; set; }

        public Func<string>? Run { get; set; }

        public Func<string, string>? Transform { get; set; }
    }
}
