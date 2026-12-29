using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>NULL constants and arguments where C# has a plain result.</summary>
public abstract class NullArgumentTests(TypesFixture fixture) : ProviderTestBase(fixture)
{
    [Fact]
    public async Task Replacing_with_null_removes_the_text()
    {
        string? none = null;

        await SameAsync(r => r.Code.Replace("b", null));
        await SameAsync(r => r.Code.Replace("b", none));
        await SameAsync(r => r.Num.Replace("1", r.Note));
    }

    [Fact]
    public async Task A_union_of_nulls_has_the_type_of_the_value()
    {
        await using var db = Db();
        var nulls = db.PvRows.Select(r => new { r.Id, N = (int?)null, T = (DateTime?)null });

        var concat = await nulls.Concat(nulls).Concat(db.PvRows.Select(r => new { r.Id, r.N, T = (DateTime?)r.At })).ToListAsync(Ct);
        var union = await nulls.Union(nulls).Union(db.PvRows.Select(r => new { r.Id, r.N, T = (DateTime?)null })).ToListAsync(Ct);

        Assert.Equal(9, concat.Count);
        Assert.Equal([null, null, null, null, null, null, null, 2, 3], concat.Select(r => r.N).Order());
        Assert.Equal(3, concat.Count(r => r.T is not null));
        Assert.Equal(5, union.Count);
    }
}

[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlNullArgumentTests(TypesPostgreSqlFixture fixture) : NullArgumentTests(fixture);

[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerNullArgumentTests(TypesSqlServerFixture fixture) : NullArgumentTests(fixture);
