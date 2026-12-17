namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>Q-14: SQL text of the newly translated members (SQL Server forms checked here, run in CI).</summary>
public sealed class MissingTranslationSqlTests
{
    [Theory]
    [InlineData("PostgreSql", "WHEN \"q\".\"Note\" IS NULL THEN -1\n    WHEN \"q\".\"Note\" = \"q\".\"Name\" THEN 0\n    WHEN \"q\".\"Note\" < \"q\".\"Name\" THEN -1\n    ELSE 1")]
    [InlineData("SqlServer", "WHEN [q].[Note] IS NULL THEN -1\n    WHEN [q].[Note] = [q].[Name] THEN 0\n    WHEN [q].[Note] < [q].[Name] THEN -1\n    ELSE 1")]
    public void String_compare_is_a_case_with_csharp_nulls(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => string.Compare(n.Note, n.Name)).ToQueryString();

        Assert.Contains(expected, sql);
    }

    [Theory]
    [InlineData("PostgreSql", "strpos(\"q\".\"Name\", @__1) - 1 AS \"E\", replace(\"q\".\"Name\", @__1, @__2) AS \"F\", btrim(\"q\".\"Name\", @__3) AS \"G\", CAST(substring(\"q\".\"Name\", 1, 1) AS character varying(1)) AS \"H\"", "upper(\"q\".\"Name\") AS \"J\"")]
    [InlineData("SqlServer", "CAST(CHARINDEX(@__1, [q].[Name]) AS int) - 1 AS [E], REPLACE([q].[Name], @__1, @__2) AS [F], TRIM(@__3 FROM [q].[Name]) AS [G], CAST(SUBSTRING([q].[Name], 1, 1) AS nvarchar(1)) AS [H]", "UPPER([q].[Name]) AS [J]")]
    public void Char_overloads_indexer_and_invariant_casing(string provider, string chars, string upper)
    {
        using var db = QxuContext.Create(provider);
        var e = 'e';

        var sql = db.Nums.Select(n => new
        {
            C = n.Name.Contains('e'),
            D = n.Name.EndsWith(e),
            E = n.Name.IndexOf('e'),
            F = n.Name.Replace('e', 'E'),
            G = n.Name.Trim('A'),
            H = n.Name[0],
            J = n.Name.ToUpperInvariant(),
        }).ToQueryString();

        // The chars written in the query are values: sent as parameters (S-5), as one-character strings.
        Assert.Contains("LIKE @__e_0_endswith", sql);
        Assert.Contains("LIKE @__0", sql);
        Assert.Contains(provider == "SqlServer" ? "@__0 nvarchar(4000) = N'%e%'" : "@__0='%e%'", sql);
        Assert.Contains(provider == "SqlServer" ? "@__3 nvarchar(4000) = N'A'" : "@__3='A'", sql);
        Assert.Contains(chars, sql);
        Assert.Contains(upper, sql);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void TrimStart_with_a_char_translates_only_where_the_server_has_it(string provider)
    {
        using var db = QxuContext.Create(provider);
        var query = db.Nums.Select(n => n.Name.TrimStart('A'));

        if (provider == "PostgreSql")
        {
            Assert.Contains("ltrim(\"q\".\"Name\", @__0)", query.ToQueryString());
        }
        else
        {
            // LTRIM(x, chars) needs SQL Server 2022: evaluated on the client in a projection, an error in a filter.
            Assert.DoesNotContain("LTRIM", query.ToQueryString());
            var error = Assert.Throws<InvalidOperationException>(() => db.Nums.Where(n => n.Name.TrimStart('A') == "x").ToQueryString());
            Assert.Contains("could not be translated", error.Message);
        }
    }

    [Theory]
    [InlineData("PostgreSql", "COUNT(CASE\n    WHEN \"q\".\"N\" IS NOT NULL THEN CASE\n        WHEN \"q\".\"N\" > 0 THEN NULL\n        ELSE 1\n    END\nEND)::int = 0 AS \"All\"")]
    [InlineData("SqlServer", "WHEN COUNT(CASE\n        WHEN [q].[N] IS NOT NULL THEN CASE\n            WHEN [q].[N] > 0 THEN NULL\n            ELSE 1\n        END\n    END) = 0 THEN CAST(1 AS bit)")]
    public void All_over_a_group_counts_failing_rows(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.GroupBy(n => n.Active).Select(g => new { g.Key, All = g.Where(x => x.N != null).All(x => x.N > 0) }).ToQueryString();

        Assert.Contains(expected, sql);
    }

    [Theory]
    [InlineData("PostgreSql", "LEFT JOIN LATERAL (")]
    [InlineData("SqlServer", "OUTER APPLY (")]
    public void A_single_result_subquery_over_another_set_joins_to_the_correlated_query(string provider, string join)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.DocRefs.Select(r => new { r.Id, db.Docs.First(d => d.Id == r.DocId).Title }).ToQueryString();

        Assert.Contains(join, sql);
        Assert.DoesNotContain("this single-result subquery", sql);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void StringComparison_overloads_name_the_argument(string provider)
    {
        using var db = QxuContext.Create(provider);

        var error = Assert.Throws<InvalidOperationException>(() => db.Nums.Where(n => n.Name.StartsWith("A", StringComparison.OrdinalIgnoreCase)).ToQueryString());

        Assert.Contains("StringComparison", error.Message);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Unknown_filter_names_list_the_known_ones(string provider)
    {
        using var db = QxuContext.Create(provider);

        var error = Assert.Throws<InvalidOperationException>(() => db.Docs.IgnoreQueryFilters(["SoftDelete", "Nope"]).ToQueryString());
        var none = Assert.Throws<InvalidOperationException>(() => db.Nums.IgnoreQueryFilters(["SoftDelete"]).ToQueryString());

        Assert.Contains("'Nope'", error.Message);
        Assert.DoesNotContain("'SoftDelete', but", error.Message);
        Assert.Contains("are: 'SoftDelete'", error.Message);
        Assert.Contains("have no named query filters", none.Message);
        Assert.DoesNotContain("WHERE", db.Docs.IgnoreQueryFilters(["SoftDelete"]).ToQueryString());
    }
}
