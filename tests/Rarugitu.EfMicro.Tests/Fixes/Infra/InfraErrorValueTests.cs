using System.Linq.Expressions;
using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Fixes.Infra;

#pragma warning disable EFM1012 // deliberate: these queries show the error at run time

/// <summary>
/// PRD §9: values of a query are in error messages only with sensitive data logging. Names, numbers and the structure of the
/// expression are always there.
/// </summary>
public sealed class InfraErrorValueTests
{
    private sealed record Secret(string Text)
    {
        public int Fail() => throw new FormatException("no number");
    }

    private static EvNoteDb Db(bool sensitive)
        => new(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").EnableSensitiveDataLogging(sensitive).Options);

    private static string Shout(string text, string other) => text + other;

    private static string Message(Func<object?> run) => Assert.ThrowsAny<InvalidOperationException>(run).Message;

    [Fact]
    public void A_translation_error_shows_values_only_with_sensitive_data_logging()
    {
        using var db = Db(false);
        using var sensitive = Db(true);
        Func<EvNoteDb, string>[] errors =
        [
            c => Message(() => c.Notes.Where(n => Shout(n.Text, "s3cret") == "x" && n.Id > 5).ToQueryString()),
            c => Message(() => c.Notes.Where(n => Shout(n.Text, "s3cret") == "x" && n.Id > 5).DeleteSql()),
            c => Message(() => c.Notes.Where(n => n.Text != "s3cret").Select(n => n.Id).DeleteSql()),
        ];

        foreach (var error in errors)
        {
            Assert.DoesNotContain("s3cret", error(db), StringComparison.Ordinal);
            Assert.Contains("s3cret", error(sensitive), StringComparison.Ordinal);
            Assert.DoesNotContain("s3cret", error(db), StringComparison.Ordinal);
        }

        Assert.Contains("'Shout(Entity<EvNote>.Text, '?')' could not be translated", errors[0](db), StringComparison.Ordinal);
    }

    [Fact]
    public void A_client_evaluation_error_of_a_shared_plan_shows_values_only_with_sensitive_data_logging()
    {
        using var db = Db(false);
        using var sensitive = Db(true);

        for (var run = 0; run < 2; run++)
        {
            Assert.Contains("'Shout(e.Text, \"s3cret\")'", Message(() => sensitive.Notes.Select(n => Shout(n.Text, "s3cret")).ToQueryString()), StringComparison.Ordinal);
            Assert.Contains("'Shout(e.Text, '?')'", Message(() => db.Notes.Select(n => Shout(n.Text, "s3cret")).ToQueryString()), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_parameter_that_cannot_be_evaluated_is_named_without_the_values_in_it()
    {
        using var db = Db(false);
        using var sensitive = Db(true);
        var fail = typeof(Secret).GetMethod(nameof(Secret.Fail))!;
        var note = Expression.Parameter(typeof(EvNote), "n");
        var byId = Expression.Lambda<Func<EvNote, bool>>(
            Expression.Equal(Expression.Property(note, nameof(EvNote.Id)), Expression.Call(Expression.Constant(new Secret("s3cret")), fail)), note);

        var message = Message(() => db.Notes.Where(byId).ToQueryString());

        Assert.DoesNotContain("s3cret", message, StringComparison.Ordinal);
        Assert.Contains("Secret).Fail()'", message, StringComparison.Ordinal);
        Assert.Contains("s3cret", Message(() => sensitive.Notes.Where(byId).ToQueryString()), StringComparison.Ordinal);
    }
}

public class EvNote
{
    public int Id { get; set; }

    public string Text { get; set; } = "";
}

public sealed class EvNoteDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<EvNote> Notes { get; set; } = null!;
}
