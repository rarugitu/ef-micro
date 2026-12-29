using System.ComponentModel.DataAnnotations.Schema;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>
/// FLT-5: an <c>applyToWrites</c> filter with a correlated subquery lets <c>UpdateAsync</c> and <c>DeleteAsync</c> reach
/// exactly the rows a query returns. The columns of the written table must not resolve to the subquery's own table when
/// that has columns of the same name, whatever the written table is called.
/// </summary>
public abstract class WriteFilterSubqueryTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    [Theory]
    [InlineData("any")]
    [InlineData("contains")]
    [InlineData("any-key")]
    [InlineData("count")]
    public async Task Entity_writes_reach_exactly_the_rows_a_query_returns(string filter)
    {
        await CheckAsync<WfsDocTable>(filter);
        await CheckAsync<WfsAliasTable>(filter);
        await CheckAsync<WfsUpperAliasTable>(filter);
        await CheckAsync<WfsSchemaDocTable>(filter);
        await CheckAsync<WfsSchemaAliasTable>(filter);
    }

    private Task CheckAsync<TTable>(string filter)
        where TTable : IWfsTable
        => filter switch
        {
            "any" => CheckAsync<TTable, WfsAny>(),
            "contains" => CheckAsync<TTable, WfsContains>(),
            "any-key" => CheckAsync<TTable, WfsAnyKey>(),
            _ => CheckAsync<TTable, WfsCount>(),
        };

    private async Task CheckAsync<TTable, TFilter>()
        where TTable : IWfsTable
        where TFilter : IWfsFilter
    {
        var table = (TTable.Schema is { } schema ? Fixture.Q(schema) + "." : "") + Fixture.Q(TTable.Name);

        // User 10 belongs to tenants 1 and 4, user 20 to tenant 2; the documents' tenants are their ids.
        await Fixture.ExecuteAsync(
            $"DELETE FROM {table}; INSERT INTO {table} VALUES (1, 1, 'a'), (2, 2, 'b'), (3, 3, 'c'), (4, 4, 'd'), (5, NULL, 'e'); "
            + $"DELETE FROM {Fixture.Q("WfsMembers")}; INSERT INTO {Fixture.Q("WfsMembers")} VALUES (1, 10, 1), (7, 10, 1), (8, 10, 4), (2, 20, 2);",
            Ct);
        await using var db = new WfsContext<TTable, TFilter>(Fixture.UseProvider(new MicroContextOptionsBuilder<WfsContext<TTable, TFilter>>()).Options) { UserId = 10 };
        var visible = await db.Docs.Select(d => d.Id).ToListAsync(Ct);
        Assert.Equal([1, 4], visible.Order());

        var updated = await WritableAsync(d => db.Docs.UpdateAsync(d, Ct));
        var partiallyUpdated = await WritableAsync(d => db.Docs.UpdateAsync(d, x => new { x.Text }, Ct));
        var deleted = await WritableAsync(d => db.Docs.DeleteAsync(d, Ct));

        Assert.Equal(visible.Order(), updated);
        Assert.Equal(visible.Order(), partiallyUpdated);
        Assert.Equal(visible.Order(), deleted);
    }

    private static async Task<List<int>> WritableAsync(Func<WfsDoc, Task> write)
    {
        var written = new List<int>();
        for (var id = 1; id <= 5; id++)
        {
            try
            {
                await write(new WfsDoc { Id = id, TenantId = id == 5 ? null : id, Text = "w" });
                written.Add(id);
            }
            catch (MicroConcurrencyException)
            {
            }
        }

        return written;
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlWriteFilterSubqueryTests(PostgreSqlWritesFixFixture fixture) : WriteFilterSubqueryTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerWriteFilterSubqueryTests(SqlServerWritesFixFixture fixture) : WriteFilterSubqueryTests(fixture);

public class WfsDoc
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    public int? TenantId { get; set; }

    public string Text { get; set; } = "";
}

[Table("WfsMembers")]
public class WfsMember
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    public int UserId { get; set; }

    public int? TenantId { get; set; }
}

/// <summary>The table of <see cref="WfsDoc"/>.</summary>
public interface IWfsTable
{
    static abstract string Name { get; }

    static abstract string? Schema { get; }
}

public sealed class WfsDocTable : IWfsTable
{
    public static string Name => "Doc";

    public static string? Schema => null;
}

/// <summary>A table named like the alias generated for the subquery's table (<see cref="WfsMember"/>: <c>w</c>).</summary>
public sealed class WfsAliasTable : IWfsTable
{
    public static string Name => "w";

    public static string? Schema => null;
}

/// <summary>The same table as <see cref="WfsAliasTable"/> on SQL Server, which compares identifiers without case by default.</summary>
public sealed class WfsUpperAliasTable : IWfsTable
{
    public static string Name => "W";

    public static string? Schema => null;
}

public sealed class WfsSchemaDocTable : IWfsTable
{
    public static string Name => "Doc";

    public static string? Schema => "wfs";
}

public sealed class WfsSchemaAliasTable : IWfsTable
{
    public static string Name => "w";

    public static string? Schema => "wfs";
}

/// <summary>The write-applied filter of <see cref="WfsDoc"/>.</summary>
public interface IWfsFilter
{
    static abstract void Apply(EntityTypeBuilder<WfsDoc> docs, WfsContext db);
}

public sealed class WfsAny : IWfsFilter
{
    public static void Apply(EntityTypeBuilder<WfsDoc> docs, WfsContext db)
        => docs.HasQueryFilter("T", d => db.Members.Any(m => m.UserId == db.UserId && m.TenantId == d.TenantId), applyToWrites: true);
}

public sealed class WfsContains : IWfsFilter
{
    public static void Apply(EntityTypeBuilder<WfsDoc> docs, WfsContext db)
        => docs.HasQueryFilter("T", d => db.Members.Where(m => m.UserId == db.UserId).Select(m => m.TenantId).Contains(d.TenantId), applyToWrites: true);
}

public sealed class WfsAnyKey : IWfsFilter
{
    public static void Apply(EntityTypeBuilder<WfsDoc> docs, WfsContext db)
        => docs.HasQueryFilter("T", d => db.Members.Any(m => m.UserId == db.UserId && m.TenantId == d.Id), applyToWrites: true);
}

public sealed class WfsCount : IWfsFilter
{
    public static void Apply(EntityTypeBuilder<WfsDoc> docs, WfsContext db)
        => docs.HasQueryFilter("T", d => db.Members.Where(m => m.UserId == db.UserId && m.TenantId == d.TenantId).Count() > 0, applyToWrites: true);
}

public abstract class WfsContext(MicroContextOptions options) : MicroContext(options)
{
    public int UserId { get; set; }

    public MicroSet<WfsDoc> Docs => Set<WfsDoc>();

    public MicroSet<WfsMember> Members => Set<WfsMember>();
}

public sealed class WfsContext<TTable, TFilter>(MicroContextOptions<WfsContext<TTable, TFilter>> options) : WfsContext(options)
    where TTable : IWfsTable
    where TFilter : IWfsFilter
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<WfsDoc>(docs =>
        {
            docs.ToTable(TTable.Name, TTable.Schema);
            TFilter.Apply(docs, this);
        });
}
