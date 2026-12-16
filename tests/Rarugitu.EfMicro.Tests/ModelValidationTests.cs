using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Rarugitu.EfMicro.Tests;

/// <summary>Invalid models fail at first use with actionable messages (MAP-11).</summary>
public class ModelValidationTests
{
    private static string ModelError<TContext>(Func<MicroContextOptions, TContext> create, bool postgres = false)
        where TContext : MicroContext
    {
        var builder = new MicroContextOptionsBuilder();
        var options = postgres ? builder.UseNpgsql("Host=unused").Options : builder.UseSqlServer("Server=unused").Options;
        using var context = create(options);
        return Assert.Throws<InvalidOperationException>(() => context.Model).Message;
    }

    [Fact]
    public void Entity_without_key_explains_how_to_fix_it()
    {
        var message = ModelError(o => new NoKeyContext(o));

        Assert.Contains("the model for context 'NoKeyContext' is invalid", message);
        Assert.Contains("'Note' has no primary key", message);
        Assert.Contains("[Keyless]", message);
    }

    [Fact]
    public void Missing_foreign_key_property_is_an_error()
    {
        var message = ModelError(o => new ShadowFkContext(o));

        Assert.Contains("no foreign key property", message);
        Assert.Contains("REL-1", message);
    }

    [Fact]
    public void Foreign_key_type_must_match_principal_key()
    {
        var message = ModelError(o => new FkTypeContext(o));

        Assert.Contains("'Line.HeaderId' is of type 'Int64' but the principal key property 'Header.Id' is of type 'Int32'", message);
    }

    [Fact]
    public void Ordinary_column_cannot_be_a_concurrency_token()
    {
        var message = ModelError(o => new BusinessTokenContext(o));

        Assert.Contains("CON-4", message);
    }

    [Fact]
    public void Row_version_type_is_checked_per_provider()
    {
        Assert.Contains("must be 'byte[]'", ModelError(o => new UintRowVersionContext(o)));
        Assert.Contains("must be 'uint'", ModelError(o => new BytesRowVersionContext(o), postgres: true));
    }

    [Fact]
    public void Unmappable_type_asks_for_a_converter()
    {
        var message = ModelError(o => new UnmappableContext(o));

        Assert.Contains("'Widget.Size'", message);
        Assert.Contains("value converter", message);
    }

    [Fact]
    public void All_errors_are_reported_together()
    {
        var message = ModelError(o => new TwoErrorsContext(o));

        Assert.Contains("'Note' has no primary key", message);
        Assert.Contains("CON-4", message);
    }

    [Fact]
    public void A_failed_model_build_is_not_cached()
    {
        var first = ModelError(o => new NoKeyContext(o));
        var second = ModelError(o => new NoKeyContext(o));

        Assert.Equal(first, second);
    }

    public class Note
    {
        public string Text { get; set; } = "";
    }

    public class Header
    {
        public int Id { get; set; }

        public List<Line> Lines { get; set; } = [];
    }

    public class Line
    {
        public int Id { get; set; }

        public long HeaderId { get; set; }

        public Header? Header { get; set; }
    }

    public class Parent
    {
        public int Id { get; set; }
    }

    public class Child
    {
        public int Id { get; set; }

        public Parent? Parent { get; set; }
    }

    public class Account
    {
        public int Id { get; set; }

        [ConcurrencyCheck]
        public string Owner { get; set; } = "";
    }

    public class UintVersioned
    {
        public int Id { get; set; }

        [Timestamp]
        public uint Version { get; set; }
    }

    public class BytesVersioned
    {
        public int Id { get; set; }

        [Timestamp]
        public byte[]? Version { get; set; }
    }

    public class Widget
    {
        public int Id { get; set; }

        [NotMapped]
        public string Ignored { get; set; } = "";

        public Uri? Size { get; set; }
    }

    private sealed class NoKeyContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<Note> Notes { get; set; } = null!;
    }

    private sealed class ShadowFkContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<Child> Children { get; set; } = null!;
    }

    private sealed class FkTypeContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<Header> Headers { get; set; } = null!;
    }

    private sealed class BusinessTokenContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<Account> Accounts { get; set; } = null!;
    }

    private sealed class UintRowVersionContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<UintVersioned> Items { get; set; } = null!;
    }

    private sealed class BytesRowVersionContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<BytesVersioned> Items { get; set; } = null!;
    }

    private sealed class UnmappableContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<Widget> Widgets { get; set; } = null!;
    }

    private sealed class TwoErrorsContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<Note> Notes { get; set; } = null!;

        public MicroSet<Account> Accounts { get; set; } = null!;
    }
}
