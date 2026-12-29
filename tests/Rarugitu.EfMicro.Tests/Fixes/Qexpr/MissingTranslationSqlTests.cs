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
            // LTRIM(x, chars) needs SQL Server 2022: an error, or evaluated on the client in a projection that allows it.
            Assert.Contains("could not be translated", Assert.Throws<InvalidOperationException>(() => query.ToQueryString()).Message);
            Assert.DoesNotContain("LTRIM", query.AllowClientEvaluation().ToQueryString());
            var error = Assert.Throws<InvalidOperationException>(() => db.Nums.Where(n => n.Name.TrimStart('A') == "x").ToQueryString());
            Assert.Contains("could not be translated", error.Message);
        }
    }

    [Theory]
    [InlineData("PostgreSql", "btrim(\"q\".\"Name\", @__0)")]
    [InlineData("SqlServer", "TRIM(@__0 FROM [q].[Name])")]
    public void Trim_with_several_chars_sends_them_as_one_string(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        // Repeated characters are sent once; a quote is a value like any other (a parameter, never SQL text).
        var sql = db.Nums.Where(n => n.Name.Trim('a', '\'', '%', 'a', '_', '[') == "x").ToQueryString();

        Assert.Contains(expected, sql);
        Assert.Contains(provider == "SqlServer" ? "@__0 nvarchar(4000) = N'a''%_['" : "@__0='a'%_['", sql);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void TrimStart_and_TrimEnd_with_several_chars_translate_only_on_PostgreSql(string provider)
    {
        using var db = QxuContext.Create(provider);
        var start = db.Nums.Where(n => n.Name.TrimStart('A', 'b') == "x");
        var end = db.Nums.Where(n => n.Name.TrimEnd('A', 'b') == "x");

        if (provider == "PostgreSql")
        {
            Assert.Contains("ltrim(\"q\".\"Name\", @__0) = @__1", start.ToQueryString());
            Assert.Contains("rtrim(\"q\".\"Name\", @__0) = @__1", end.ToQueryString());
            Assert.Contains("@__0='Ab'", end.ToQueryString());
        }
        else
        {
            // LTRIM/RTRIM(x, chars) need SQL Server 2022: an error, or evaluated on the client in a projection that allows it.
            Assert.Contains("could not be translated", Assert.Throws<InvalidOperationException>(() => start.ToQueryString()).Message);
            Assert.Contains("could not be translated", Assert.Throws<InvalidOperationException>(() => end.ToQueryString()).Message);
            Assert.DoesNotContain("TRIM", db.Nums.AllowClientEvaluation().Select(n => n.Name.TrimEnd('A', 'b')).ToQueryString());
        }
    }

    [Theory]
    [InlineData("PostgreSql", "btrim(\"q\".\"Name\") = ", "rtrim(\"q\".\"Name\", @__0)")]
    [InlineData("SqlServer", "LTRIM(RTRIM([q].[Name])) = ", "TRIM(@__0 FROM [q].[Name])")]
    public void Trim_with_no_chars_trims_white_space_and_one_char_is_the_char_form(string provider, string none, string one)
    {
        using var db = QxuContext.Create(provider);

        // C# trims white space when the array is empty or null, as Trim() does.
        Assert.Contains(none, db.Nums.Where(n => n.Name.Trim(new char[] { }) == "x").ToQueryString());
        Assert.Contains(none, db.Nums.Where(n => n.Name.Trim((char[]?)null) == "x").ToQueryString());
        var single = provider == "SqlServer"
            ? db.Nums.Where(n => n.Name.Trim(new[] { 'A', 'A' }) == "x")
            : db.Nums.Where(n => n.Name.TrimEnd(new[] { 'A' }) == "x");
        Assert.Contains(one, single.ToQueryString());
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Trim_with_a_captured_char_array_is_not_translated(string provider)
    {
        using var db = QxuContext.Create(provider);
        var chars = new[] { 'a', 'b' };

        var error = Assert.Throws<InvalidOperationException>(() => db.Nums.Where(n => n.Name.Trim(chars) == "x").ToQueryString());

        Assert.Contains("could not be translated", error.Message);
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
    [InlineData("PostgreSql", "SELECT (@__start_0 AT TIME ZONE 'UTC' + make_interval(months => \"q\".\"I\")) AT TIME ZONE 'UTC' AS \"A\", CAST(@__day_1 + make_interval(days => \"q\".\"I\") AS date) AS \"B\"")]
    [InlineData("SqlServer", "SELECT DATEADD(month, [q].[I], @__start_0) AS [A], DATEADD(day, [q].[I], @__day_1) AS [B]")]
    public void Date_functions_take_values_from_outside_the_query(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var day = new DateOnly(2024, 1, 1);

        Assert.Contains(expected, db.Nums.Select(n => new { A = start.AddMonths(n.I), B = day.AddDays(n.I) }).ToQueryString());
        Assert.Contains("SELECT DISTINCT", db.Nums.Select(n => new { D = start.AddDays(n.I) }).Distinct().Select(x => 1).ToQueryString());
        Assert.Contains("JOIN", db.Docs.Select(d => d.Refs.Select(r => day.AddDays(r.Id)).ToList()).ToQueryString());
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void A_conditional_is_null_where_the_branch_it_selects_is(string provider)
    {
        using var db = QxuContext.Create(provider);

        // Written by mappers: an entity or null. A created object is never null.
        var entity = db.Docs.Select(d => (d.Refs.Any() ? d.Refs.FirstOrDefault() : null) == null ? null : d.Title).ToQueryString();
        var member = db.DocRefs.Select(r => new { r.Id, Doc = r.Id > 5 ? r.Doc : null }).Where(x => x.Doc == null).Select(x => x.Id).ToQueryString();
        var created = db.DocRefs.Where(r => (r.Id > 5 ? new { r.DocId } : null) != null).Select(r => r.Id).ToQueryString();
        var branches = db.Nums.Where(n => (n.N > 5 ? null : n.I > 5 ? new { n.J } : null) == null).Select(n => n.Id).ToQueryString();

        Assert.Contains("WHEN NOT (EXISTS (", entity);
        Assert.Contains(provider == "SqlServer" ? "OR [q2].[Id] IS NULL THEN NULL" : "OR \"q2\".\"Id\" IS NULL THEN NULL", entity);
        Assert.EndsWith(provider == "SqlServer" ? "WHERE [q].[Id] <= 5 OR [q1].[Id] IS NULL" : "WHERE \"q\".\"Id\" <= 5 OR \"q1\".\"Id\" IS NULL", member);
        Assert.EndsWith(provider == "SqlServer" ? "WHERE [q].[Id] > 5" : "WHERE \"q\".\"Id\" > 5", created);
        Assert.EndsWith(provider == "SqlServer" ? "WHERE [q].[N] > 5 OR [q].[I] <= 5" : "WHERE \"q\".\"N\" > 5 OR \"q\".\"I\" <= 5", branches);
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
