namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>M-10: members of an optional struct complex type (<c>Size? Opt</c>) are queryable.</summary>
public abstract class OptionalStructMemberTests(QexprFixture fixture) : QexprTestBase(fixture)
{
    [Fact]
    public async Task HasValue_and_Value_members_filter_like_csharp()
    {
        await using var db = Db();

        var withValue = await db.Nums.Where(n => n.Opt.HasValue).Select(n => n.Id).OrderBy(i => i).ToListAsync(Ct);
        var without = await db.Nums.Where(n => !n.Opt.HasValue).Select(n => n.Id).OrderBy(i => i).ToListAsync(Ct);
        var wide = await db.Nums.Where(n => n.Opt.HasValue && n.Opt.Value.W > 2).Select(n => n.Id).OrderBy(i => i).ToListAsync(Ct);
        var tall = await db.Nums.Where(n => n.Opt!.Value.H == 4).Select(n => n.Id).ToListAsync(Ct);

        Assert.Equal(ExpectedNums.Where(n => n.Opt.HasValue).Select(n => n.Id).Order(), withValue);
        Assert.Equal(ExpectedNums.Where(n => !n.Opt.HasValue).Select(n => n.Id).Order(), without);
        Assert.Equal(ExpectedNums.Where(n => n.Opt.HasValue && n.Opt.Value.W > 2).Select(n => n.Id).Order(), wide);
        Assert.Equal([2], tall);
    }

    [Fact]
    public async Task HasValue_and_Value_members_project_like_csharp()
    {
        await using var db = Db();

        var actual = await db.Nums.OrderBy(n => n.Id)
            .Select(n => new { n.Id, Has = n.Opt.HasValue, W = n.Opt.HasValue ? n.Opt.Value.W : -1, Opt = n.Opt })
            .ToListAsync(Ct);
        var values = await db.Nums.Where(n => n.Opt.HasValue).OrderBy(n => n.Id).Select(n => n.Opt!.Value).ToListAsync(Ct);
        var expected = ExpectedNums.OrderBy(n => n.Id)
            .Select(n => new { n.Id, Has = n.Opt.HasValue, W = n.Opt.HasValue ? n.Opt.Value.W : -1, Opt = n.Opt })
            .ToList();

        Assert.Equal(expected, actual);
        Assert.Equal(ExpectedNums.Where(n => n.Opt.HasValue).OrderBy(n => n.Id).Select(n => n.Opt!.Value), values);
    }

    [Fact]
    public async Task Value_of_a_missing_struct_is_a_clear_error()
    {
        await using var db = Db();

        var whole = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Nums.Where(n => n.Id == 1).Select(n => n.Opt!.Value).ToListAsync(Ct));
        var member = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Nums.Where(n => n.Id == 1).Select(n => n.Opt!.Value.W).ToListAsync(Ct));

        Assert.Contains("returned NULL", whole.Message);
        Assert.Contains("returned NULL", member.Message);
    }
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class OptionalStructMemberTests_PostgreSql(QexprPostgreSqlFixture fixture) : OptionalStructMemberTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class OptionalStructMemberTests_SqlServer(QexprSqlServerFixture fixture) : OptionalStructMemberTests(fixture);
