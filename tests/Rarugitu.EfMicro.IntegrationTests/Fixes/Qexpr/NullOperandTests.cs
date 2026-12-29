namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>Expressions over NULL operands give what C# gives for null (QRY-7).</summary>
public abstract class NullOperandTests(QexprFixture fixture) : CastTestBase(fixture)
{
    [Fact]
    public async Task A_comparison_with_null_is_false_wherever_its_value_is_used()
    {
        await SameRowsAsync(
            c => !(c.Flag ?? (c.M > 1)),
            c => c.Flag ?? (c.M > 1),
            c => c.NumFlag ?? (c.M > 1),
#pragma warning disable CS0472 // always false in C#, which is what is tested
            c => (bool?)(c.M > 1) == null,
#pragma warning restore CS0472
            c => ((bool?)(c.M > 1)) ?? true,
            c => (c.Flag & (c.M > 1)) == null,
            c => (c.Flag | (c.M > 1)) == null,
            c => c.Flag == (c.M > 1),
            c => (c.Flag ^ (c.M > 1)) == null);
        await SameValuesAsync(q => q.Select(c => new { A = c.Flag ?? (c.M > 1), B = (bool?)(c.M > 1), C = c.Flag & (c.M > 1) }));

        await using var db = Db();
        await using var transaction = await db.BeginTransactionAsync(Ct);
        await db.Casts.ExecuteUpdateAsync(s => s.SetProperty(c => c.Flag, c => c.M > 1).SetProperty(c => c.NumFlag, c => c.M > 1), Ct);
        Assert.Equal(
            CastSeed.Rows.Select(c => new { Flag = (bool?)(c.M > 1), NumFlag = (bool?)(c.M > 1) }).ToList(),
            await db.Casts.OrderBy(c => c.Id).Select(c => new { c.Flag, c.NumFlag }).ToListAsync(Ct));
    }

    [Fact]
    public async Task A_null_boolean_is_written_as_null_to_a_boolean_stored_as_a_number()
    {
        await using var db = Db();
        await using var transaction = await db.BeginTransactionAsync(Ct);
        await db.Casts.ExecuteUpdateAsync(s => s.SetProperty(c => c.NumFlag, c => c.Flag), Ct);
        Assert.Equal(CastSeed.Rows.Select(c => c.Flag).ToList(), await db.Casts.OrderBy(c => c.Id).Select(c => c.NumFlag).ToListAsync(Ct));

        await db.Casts.ExecuteUpdateAsync(s => s.SetProperty(c => c.NumFlag, c => !c.Flag), Ct);
        Assert.Equal(CastSeed.Rows.Select(c => !c.Flag).ToList(), await db.Casts.OrderBy(c => c.Id).Select(c => c.NumFlag).ToListAsync(Ct));
    }

    [Fact]
    public async Task Not_of_a_null_boolean_is_null()
    {
        await SameRowsAsync(
            c => !c.NumFlag == false,
            c => !c.NumFlag == true,
            c => !c.NumFlag == null,
            c => !c.NumFlag != true,
            c => !(!c.NumFlag) == null,
            c => !c.Flag == null,
            c => (!c.NumFlag ?? true));
        await SameValuesAsync(q => q.Select(c => new { A = !c.NumFlag, B = !c.Flag, C = !(!c.NumFlag) }));
    }

    [Fact]
    public async Task A_converted_boolean_meets_a_boolean_with_its_null()
    {
        await SameRowsAsync(
            c => c.NumFlag == c.Flag,
            c => c.Flag != c.NumFlag,
            c => c.NumFlag == (c.M > 1),
            c => c.NumFlag != (c.M > 1),
            c => (c.NumFlag ^ c.Flag) == null,
            c => (c.NumFlag ^ (c.M > 1)) == null);
        await SameValuesAsync(q => q.Select(c => new { A = c.NumFlag == c.Flag, B = c.NumFlag ^ (c.M > 1) }));
    }

    [Fact]
    public async Task ToString_of_a_null_value_is_empty()
    {
        await SameRowsAsync(
            c => c.M.ToString() == "",
            c => c.M.ToString() == "5",
            c => c.OptDec.ToString() == "",
            c => c.OptGuid.ToString() == "",
            c => c.OptState.ToString() == "",
            c => c.M.ToString() != "0",
            c => ((int?)c.OptState).ToString() == "");
        await SameValuesAsync(q => q.Select(c => new { A = c.M.ToString(), B = c.OptGuid == null ? c.OptGuid.ToString() : "x", C = c.OptState.ToString(), D = c.Rank.ToString() }));
    }
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class NullOperandTests_PostgreSql(QexprPostgreSqlFixture fixture) : NullOperandTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class NullOperandTests_SqlServer(QexprSqlServerFixture fixture) : NullOperandTests(fixture);
