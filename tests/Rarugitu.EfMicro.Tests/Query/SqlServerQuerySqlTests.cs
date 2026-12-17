namespace Rarugitu.EfMicro.Tests.Queries;

/// <summary>Exact SQL Server SQL for every query translation (generated from <see cref="QuerySqlScenarios"/>, then reviewed).</summary>
public sealed class SqlServerQuerySqlTests
{
    private static void AssertSql(string scenario, string expected)
        => Assert.Equal(expected, QuerySqlScenarios.All().Single(s => s.Name == scenario).Render(LibraryContexts.SqlServer()));

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Where_with_bool_column_and_literal()
        => AssertSql(
            nameof(Where_with_bool_column_and_literal),
            """
            DECLARE @__0 nvarchar(100) = N'x';

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[IsActive] = CAST(1 AS bit) AND [a].[Name] = @__0
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Negated_equality_with_one_nullable_side_includes_nulls()
        => AssertSql(
            nameof(Negated_equality_with_one_nullable_side_includes_nulls),
            """
            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Country] <> [a].[Name] OR [a].[Country] IS NULL
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Negated_equality_with_two_nullable_sides_and_a_navigation()
        => AssertSql(
            nameof(Negated_equality_with_two_nullable_sides_and_a_navigation),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            INNER JOIN [Authors] AS [a] ON [b].[AuthorId] = [a].[Id]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND (CAST([b].[Pages] AS float) <> [a].[Rating] OR [b].[Pages] IS NULL OR [a].[Rating] IS NULL) AND ([b].[Pages] IS NOT NULL OR [a].[Rating] IS NOT NULL)
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Negated_nullable_bool_comparison_includes_nulls()
        => AssertSql(
            nameof(Negated_nullable_bool_comparison_includes_nulls),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND ([b].[IsAvailable] <> CAST(1 AS bit) OR [b].[IsAvailable] IS NULL)
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Nullable_bool_not_equal_includes_nulls()
        => AssertSql(
            nameof(Nullable_bool_not_equal_includes_nulls),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND ([b].[IsAvailable] <> CAST(0 AS bit) OR [b].[IsAvailable] IS NULL)
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Negated_conjunction_uses_De_Morgan_with_null_checks()
        => AssertSql(
            nameof(Negated_conjunction_uses_De_Morgan_with_null_checks),
            """
            DECLARE @__0 nvarchar(4000) = N'PL';

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Country] <> @__0 OR [a].[Country] IS NULL OR [a].[Rating] <= 3E0 OR [a].[Rating] IS NULL
            """);

    [Fact]
    [Trait("Requirement", "VAL-5")]
    public void Converted_bool_as_predicate_compares_with_converted_true()
        => AssertSql(
            nameof(Converted_bool_as_predicate_compares_with_converted_true),
            """
            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[IsVip] = 1
            """);

    [Fact]
    [Trait("Requirement", "VAL-5")]
    public void Negated_converted_bool_in_disjunction()
        => AssertSql(
            nameof(Negated_converted_bool_in_disjunction),
            """
            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[IsVip] <> 1 OR [a].[IsActive] = CAST(1 AS bit)
            """);

    [Fact]
    [Trait("Requirement", "VAL-5")]
    public void Converted_bool_in_projection()
        => AssertSql(
            nameof(Converted_bool_in_projection),
            """
            SELECT [a].[Id], [a].[IsVip], CASE
                WHEN [a].[IsVip] = 1 AND [a].[IsActive] = CAST(1 AS bit) THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END AS [Both]
            FROM [Authors] AS [a]
            """);

    [Fact]
    [Trait("Requirement", "QRY-9")]
    public void Contains_on_array_binds_through_span_and_pads_parameters()
        => AssertSql(
            nameof(Contains_on_array_binds_through_span_and_pads_parameters),
            """
            DECLARE @__ids_0_0 int = 1;
            DECLARE @__ids_0_1 int = 2;
            DECLARE @__ids_0_2 int = 3;
            DECLARE @__ids_0_3 int = 3;

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Id] IN (@__ids_0_0, @__ids_0_1, @__ids_0_2, @__ids_0_3)
            """);

    [Fact]
    [Trait("Requirement", "QRY-9")]
    public void Negated_Contains_on_list()
        => AssertSql(
            nameof(Negated_Contains_on_list),
            """
            DECLARE @__list_0_0 int = 4;
            DECLARE @__list_0_1 int = 5;

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Id] NOT IN (@__list_0_0, @__list_0_1)
            """);

    [Fact]
    [Trait("Requirement", "QRY-9")]
    public void Contains_on_literal_array_uses_constants()
        => AssertSql(
            nameof(Contains_on_literal_array_uses_constants),
            """
            DECLARE @__0_0 nvarchar(4000) = N'PL';
            DECLARE @__0_1 nvarchar(4000) = N'DE';

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Country] IN (@__0_0, @__0_1)
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Count_after_Skip_and_Take_uses_a_subquery()
        => AssertSql(
            nameof(Count_after_Skip_and_Take_uses_a_subquery),
            """
            DECLARE @__p_0 int = 1;
            DECLARE @__p_1 int = 2;

            SELECT COUNT(*)
            FROM (
                SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
                FROM [Authors] AS [a]
                WHERE @__p_1 > 0
                ORDER BY [a].[Id]
                OFFSET @__p_0 ROWS FETCH NEXT CASE
                    WHEN @__p_1 > 0 THEN @__p_1
                    ELSE 1
                END ROWS ONLY
            ) AS [a0]
            """);

    [Fact]
    [Trait("Requirement", "VAL-1")]
    public void Complex_type_compared_to_null_checks_all_columns()
        => AssertSql(
            nameof(Complex_type_compared_to_null_checks_all_columns),
            """
            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Contact_Email] IS NULL AND [a].[Contact_Phone] IS NULL
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void String_matching_escapes_parameters_and_literals()
        => AssertSql(
            nameof(String_matching_escapes_parameters_and_literals),
            """
            DECLARE @__name_0_contains nvarchar(100) = N'%a\%b\_c\[d%';
            DECLARE @__0 nvarchar(100) = N'ab%';

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Name] LIKE @__name_0_contains ESCAPE N'\' AND [a].[Name] LIKE @__0 AND RIGHT([a].[Country], LEN([a].[Name])) = [a].[Name]
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void String_functions_and_concatenation()
        => AssertSql(
            nameof(String_functions_and_concatenation),
            """
            DECLARE @__0 nvarchar(100) = N'x';
            DECLARE @__1 nvarchar(100) = N'a';
            DECLARE @__2 nvarchar(100) = N'b';
            DECLARE @__3 nvarchar(100) = N'-';

            SELECT UPPER([a].[Name]) AS [U], CAST(LEN([a].[Name]) AS int) AS [L], SUBSTRING([a].[Name], 2, 2) AS [S], CHARINDEX(@__0, [a].[Name]) - 1 AS [I], REPLACE([a].[Name], @__1, @__2) AS [R], LTRIM(RTRIM([a].[Name])) AS [T], CASE
                WHEN [a].[Country] IS NULL OR [a].[Country] = N'' THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END AS [E], [a].[Name] + @__3 + COALESCE([a].[Country], N'') + CAST([a].[Id] AS nvarchar(max)) AS [C]
            FROM [Authors] AS [a]
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void Math_functions()
        => AssertSql(
            nameof(Math_functions),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 decimal(10,2) = 10.0;

            SELECT ABS([b].[Price]) AS [A], ROUND([b].[Price], 1) AS [R], FLOOR([b].[Price]) AS [F], CASE
                WHEN [b].[Price] >= @__0 THEN [b].[Price]
                ELSE @__0
            END AS [M]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void DateTime_members_and_AddDays()
        => AssertSql(
            nameof(DateTime_members_and_AddDays),
            """
            DECLARE @__cutoff_0 datetime2 = '2024-01-01T00:00:00.0000000';
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT DATEPART(month, [b].[PublishedAt])
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND DATEPART(year, [b].[PublishedAt]) = 2020 AND DATEADD(day, 3, [b].[PublishedAt]) > @__cutoff_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void DateOnly_TimeOnly_and_DateTimeOffset_members()
        => AssertSql(
            nameof(DateOnly_TimeOnly_and_DateTimeOffset_members),
            """
            SELECT [e].[Id], [e].[Day], [e].[At], [e].[Starts], [e].[Duration], [e].[Kind]
            FROM [Events] AS [e]
            WHERE DATEPART(year, [e].[Day]) = 2020 AND DATEPART(hour, [e].[At]) > 3 AND DATEPART(day, [e].[Starts]) = 2
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void Like_function()
        => AssertSql(
            nameof(Like_function),
            """
            DECLARE @__0 nvarchar(100) = N'%x%';

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Name] LIKE @__0
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Equality_with_a_nullable_parameter()
        => AssertSql(
            nameof(Equality_with_a_nullable_parameter),
            """
            DECLARE @__nullName_0 nvarchar(4000) = NULL;

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Country] = @__nullName_0 OR ([a].[Country] IS NULL AND @__nullName_0 IS NULL)
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Coalesce_and_conditional()
        => AssertSql(
            nameof(Coalesce_and_conditional),
            """
            DECLARE @__0 nvarchar(4000) = N'none';
            DECLARE @__1 nvarchar(4000) = N'good';
            DECLARE @__2 nvarchar(4000) = N'bad';

            SELECT COALESCE([a].[Country], @__0) AS [N], CASE
                WHEN [a].[Rating] > 3E0 THEN @__1
                ELSE @__2
            END AS [C]
            FROM [Authors] AS [a]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void HasFlag()
        => AssertSql(
            nameof(HasFlag),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[Genre] & 2 = 2
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void First_with_predicate()
        => AssertSql(
            nameof(First_with_predicate),
            """
            SELECT TOP(1) [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Id] > 1
            ORDER BY [a].[Name]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void SingleOrDefault_takes_two_rows()
        => AssertSql(
            nameof(SingleOrDefault_takes_two_rows),
            """
            SELECT TOP(2) [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Id] = 1
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Last_reverses_the_ordering()
        => AssertSql(
            nameof(Last_reverses_the_ordering),
            """
            SELECT TOP(1) [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            ORDER BY [a].[Name] DESC
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Any_becomes_EXISTS()
        => AssertSql(
            nameof(Any_becomes_EXISTS),
            """
            SELECT CASE
                WHEN EXISTS (
                    SELECT 1
                    FROM [Authors] AS [a]
                    WHERE [a].[IsActive] = CAST(1 AS bit)
                ) THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void All_becomes_NOT_EXISTS_of_the_negated_predicate()
        => AssertSql(
            nameof(All_becomes_NOT_EXISTS_of_the_negated_predicate),
            """
            SELECT CASE
                WHEN NOT (EXISTS (
                    SELECT 1
                    FROM [Authors] AS [a]
                    WHERE [a].[Rating] <= 2E0 OR [a].[Rating] IS NULL
                )) THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Sum_of_empty_is_zero()
        => AssertSql(
            nameof(Sum_of_empty_is_zero),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT COALESCE(SUM([b].[Price]), 0.0)
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Average_of_int_uses_floating_point()
        => AssertSql(
            nameof(Average_of_int_uses_floating_point),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT AVG(CAST([b].[Pages] AS float))
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Max()
        => AssertSql(
            nameof(Max),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT MAX([b].[Price])
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Distinct()
        => AssertSql(
            nameof(Distinct),
            """
            SELECT DISTINCT [a].[Country]
            FROM [Authors] AS [a]
            """);

    [Fact]
    [Trait("Requirement", "REL-2")]
    public void Reference_navigation_in_where_is_an_inner_join()
        => AssertSql(
            nameof(Reference_navigation_in_where_is_an_inner_join),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 nvarchar(100) = N'x';

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            INNER JOIN [Authors] AS [a] ON [b].[AuthorId] = [a].[Id]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [a].[Name] = @__0
            """);

    [Fact]
    [Trait("Requirement", "REL-2")]
    public void Collection_navigation_count_is_a_filtered_subquery()
        => AssertSql(
            nameof(Collection_navigation_count_is_a_filtered_subquery),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE (
                SELECT COUNT(*)
                FROM [Books] AS [b]
                WHERE [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ) > 2
            """);

    [Fact]
    [Trait("Requirement", "REL-2")]
    public void Collection_navigation_any_is_EXISTS()
        => AssertSql(
            nameof(Collection_navigation_any_is_EXISTS),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 decimal(10,2) = 10.0;

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE EXISTS (
                SELECT 1
                FROM [Books] AS [b]
                WHERE [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[Price] > @__0
            )
            """);

    [Fact]
    [Trait("Requirement", "REL-3")]
    public void Include_collection_orders_by_keys()
        => AssertSql(
            nameof(Include_collection_orders_by_keys),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone], [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Authors] AS [a]
            LEFT JOIN [Books] AS [b] ON [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ORDER BY [a].[Id], [b].[Id]
            """);

    [Fact]
    [Trait("Requirement", "REL-3")]
    public void ThenInclude_joins_each_level()
        => AssertSql(
            nameof(ThenInclude_joins_each_level),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone], [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId], [r].[Id], [r].[BookId], [r].[Stars], [r].[Comment], [r].[CreatedAt]
            FROM [Authors] AS [a]
            LEFT JOIN [Books] AS [b] ON [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            LEFT JOIN [Reviews] AS [r] ON [b].[Id] = [r].[BookId]
            ORDER BY [a].[Id], [b].[Id], [r].[Id]
            """);

    [Fact]
    [Trait("Requirement", "REL-5a")]
    public void AsSplitQuery_loads_each_collection_separately()
        => AssertSql(
            nameof(AsSplitQuery_loads_each_collection_separately),
            """
            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            ORDER BY [a].[Id]

            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Id], [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Authors] AS [a]
            INNER JOIN [Books] AS [b] ON [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ORDER BY [a].[Id], [b].[Id]
            """);

    [Fact]
    [Trait("Requirement", "REL-6")]
    public void Filtered_include_on_a_paged_root()
        => AssertSql(
            nameof(Filtered_include_on_a_paged_root),
            """
            DECLARE @__p_0 int = 5;
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 decimal(10,2) = 5.0;

            SELECT [a0].[Id], [a0].[Name], [a0].[Country], [a0].[IsActive], [a0].[IsVip], [a0].[Rating], [a0].[Born], [a0].[Contact_Email], [a0].[Contact_Phone], [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM (
                SELECT TOP(@__p_0) [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
                FROM [Authors] AS [a]
                ORDER BY [a].[Name], [a].[Id]
            ) AS [a0]
            LEFT JOIN [Books] AS [b] ON [a0].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[Price] > @__0
            ORDER BY [a0].[Name], [a0].[Id], [b].[Title], [b].[Id]
            """);

    [Fact]
    [Trait("Requirement", "REL-3")]
    public void Include_reference()
        => AssertSql(
            nameof(Include_reference),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId], [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Books] AS [b]
            INNER JOIN [Authors] AS [a] ON [b].[AuthorId] = [a].[Id]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "REL-7")]
    public void Many_to_many_include_through_the_join_entity()
        => AssertSql(
            nameof(Many_to_many_include_through_the_join_entity),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId], [b0].[BookId], [b0].[TagId], [t].[Id], [t].[Label]
            FROM [Books] AS [b]
            LEFT JOIN [BookTags] AS [b0] ON [b].[Id] = [b0].[BookId]
            LEFT JOIN [Tags] AS [t] ON [b0].[TagId] = [t].[Id]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ORDER BY [b].[Id], [b0].[BookId], [b0].[TagId]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Join()
        => AssertSql(
            nameof(Join),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Title], [a].[Name]
            FROM [Books] AS [b]
            INNER JOIN [Authors] AS [a] ON [b].[AuthorId] = [a].[Id]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void LeftJoin_with_a_filtered_inner_side()
        => AssertSql(
            nameof(LeftJoin_with_a_filtered_inner_side),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Name], CASE
                WHEN [b0].[Id] IS NULL THEN NULL
                ELSE [b0].[Title]
            END AS [Title]
            FROM [Authors] AS [a]
            LEFT JOIN (
                SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
                FROM [Books] AS [b]
                WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ) AS [b0] ON [a].[Id] = [b0].[AuthorId]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void GroupJoin_SelectMany_DefaultIfEmpty_is_a_left_join()
        => AssertSql(
            nameof(GroupJoin_SelectMany_DefaultIfEmpty_is_a_left_join),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Name], [b].[Title]
            FROM [Authors] AS [a]
            LEFT JOIN [Books] AS [b] ON [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [a].[Id] = [b].[AuthorId]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void GroupBy_with_aggregates_and_conditional_count()
        => AssertSql(
            nameof(GroupBy_with_aggregates_and_conditional_count),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 decimal(10,2) = 10.0;

            SELECT [b].[AuthorId], COUNT(*) AS [Count], MAX([b].[Price]) AS [Max], COUNT(CASE
                WHEN [b].[Price] < @__0 THEN 1
            END) AS [Cheap]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            GROUP BY [b].[AuthorId]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void GroupBy_composite_key_with_having()
        => AssertSql(
            nameof(GroupBy_composite_key_with_having),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[AuthorId], [b].[Genre], COALESCE(SUM([b].[Price]), 0.0) AS [S]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            GROUP BY [b].[AuthorId], [b].[Genre]
            HAVING COUNT(*) > 1
            """);

    [Fact]
    [Trait("Requirement", "QRY-3")]
    public void Union()
        => AssertSql(
            nameof(Union),
            """
            SELECT [a0].[Name]
            FROM (
                SELECT [a].[Name]
                FROM [Authors] AS [a]
                UNION
                SELECT [t].[Label] AS [Name]
                FROM [Tags] AS [t]
            ) AS [a0]
            """);

    [Fact]
    [Trait("Requirement", "QRY-3")]
    public void Concat_of_entities()
        => AssertSql(
            nameof(Concat_of_entities),
            """
            SELECT [a1].[Id], [a1].[Name], [a1].[Country], [a1].[IsActive], [a1].[IsVip], [a1].[Rating], [a1].[Born], [a1].[Contact_Email], [a1].[Contact_Phone]
            FROM (
                SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
                FROM [Authors] AS [a]
                WHERE [a].[Id] < 3
                UNION ALL
                SELECT [a0].[Id], [a0].[Name], [a0].[Country], [a0].[IsActive], [a0].[IsVip], [a0].[Rating], [a0].[Born], [a0].[Contact_Email], [a0].[Contact_Phone]
                FROM [Authors] AS [a0]
                WHERE [a0].[Id] > 10
            ) AS [a1]
            """);

    [Fact]
    [Trait("Requirement", "QRY-3")]
    public void Collection_projection()
        => AssertSql(
            nameof(Collection_projection),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 decimal(10,2) = 1.0;

            SELECT [a].[Name], [a].[Id], [b].[Id], [b].[Title]
            FROM [Authors] AS [a]
            LEFT JOIN [Books] AS [b] ON [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[Price] > @__0
            ORDER BY [a].[Id], [b].[Id]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Member_init_DTO_with_navigation()
        => AssertSql(
            nameof(Member_init_DTO_with_navigation),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[Title], [a].[Name]
            FROM [Books] AS [b]
            INNER JOIN [Authors] AS [a] ON [b].[AuthorId] = [a].[Id]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Record_constructor_projection()
        => AssertSql(
            nameof(Record_constructor_projection),
            """
            SELECT [a].[Id], [a].[Name]
            FROM [Authors] AS [a]
            """);

    [Fact]
    [Trait("Requirement", "FLT-4")]
    public void IgnoreQueryFilters_by_name()
        => AssertSql(
            nameof(IgnoreQueryFilters_by_name),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            WHERE [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void SelectMany_over_navigation()
        => AssertSql(
            nameof(SelectMany_over_navigation),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Authors] AS [a]
            INNER JOIN [Books] AS [b] ON [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void SelectMany_with_filtered_navigation_and_result_selector()
        => AssertSql(
            nameof(SelectMany_with_filtered_navigation_and_result_selector),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 decimal(10,2) = 3.0;

            SELECT [a].[Name], [b].[Title]
            FROM [Authors] AS [a]
            INNER JOIN [Books] AS [b] ON [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[Price] > @__0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Cast_to_double()
        => AssertSql(
            nameof(Cast_to_double),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT CAST([b].[Price] AS float)
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void Guid_comparison()
        => AssertSql(
            nameof(Guid_comparison),
            """
            DECLARE @__Empty_0 uniqueidentifier = '00000000-0000-0000-0000-000000000000';

            SELECT [e].[Id], [e].[Day], [e].[At], [e].[Starts], [e].[Duration], [e].[Kind]
            FROM [Events] AS [e]
            WHERE [e].[Id] = @__Empty_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void OrderBy_ThenByDescending_Skip_Take()
        => AssertSql(
            nameof(OrderBy_ThenByDescending_Skip_Take),
            """
            DECLARE @__p_0 int = 2;
            DECLARE @__p_1 int = 3;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND @__p_1 > 0
            ORDER BY [b].[AuthorId], [b].[Price] DESC
            OFFSET @__p_0 ROWS FETCH NEXT CASE
                WHEN @__p_1 > 0 THEN @__p_1
                ELSE 1
            END ROWS ONLY
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Nullable_HasValue_and_Value()
        => AssertSql(
            nameof(Nullable_HasValue_and_Value),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[Pages] IS NOT NULL AND [b].[Pages] > 3
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void GetValueOrDefault_is_COALESCE()
        => AssertSql(
            nameof(GetValueOrDefault_is_COALESCE),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND COALESCE([b].[Pages], 0) > 3
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Nullable_comparison_in_projection_is_never_null()
        => AssertSql(
            nameof(Nullable_comparison_in_projection_is_never_null),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], CASE
                WHEN [b].[Pages] > 3 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END AS [Cheap]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Min_of_nullable()
        => AssertSql(
            nameof(Min_of_nullable),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT MIN([b].[Pages])
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void ElementAt()
        => AssertSql(
            nameof(ElementAt),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ORDER BY [b].[Id]
            OFFSET 3 ROWS FETCH NEXT 1 ROWS ONLY
            """);

    [Fact]
    [Trait("Requirement", "VAL-5")]
    public void Enum_comparison_uses_the_stored_value()
        => AssertSql(
            nameof(Enum_comparison_uses_the_stored_value),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[Genre] = 1
            """);

    [Fact]
    [Trait("Requirement", "VAL-1")]
    public void Complex_type_member_and_projection()
        => AssertSql(
            nameof(Complex_type_member_and_projection),
            """
            DECLARE @__0 nvarchar(4000) = N'x';

            SELECT [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Contact_Email] = @__0
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void ToString_is_a_cast()
        => AssertSql(
            nameof(ToString_is_a_cast),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT CAST([b].[Id] AS nvarchar(max))
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "REL-2")]
    public void Navigation_chain_in_projection_to_a_filtered_entity()
        => AssertSql(
            nameof(Navigation_chain_in_projection_to_a_filtered_entity),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [r].[Stars], [b0].[Title], [a].[Name]
            FROM [Reviews] AS [r]
            INNER JOIN (
                SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
                FROM [Books] AS [b]
                WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ) AS [b0] ON [r].[BookId] = [b0].[Id]
            INNER JOIN [Authors] AS [a] ON [b0].[AuthorId] = [a].[Id]
            """);

    [Fact]
    [Trait("Requirement", "REL-2")]
    public void FirstOrDefault_over_navigation_in_projection()
        => AssertSql(
            nameof(FirstOrDefault_over_navigation_in_projection),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Name], (
                SELECT TOP(1) [b].[Title]
                FROM [Books] AS [b]
                WHERE [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
                ORDER BY [b].[PublishedAt] DESC
            ) AS [Latest]
            FROM [Authors] AS [a]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Contains_over_a_subquery()
        => AssertSql(
            nameof(Contains_over_a_subquery),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Id] IN (
                SELECT [b].[AuthorId]
                FROM [Books] AS [b]
                WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            )
            """);

    [Fact]
    [Trait("Requirement", "QRY-12")]
    public void TagWith()
        => AssertSql(
            nameof(TagWith),
            """
            -- hello

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void RightJoin()
        => AssertSql(
            nameof(RightJoin),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Name], [b0].[Title]
            FROM (
                SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
                FROM [Books] AS [b]
                WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ) AS [b0]
            RIGHT JOIN [Authors] AS [a] ON [b0].[AuthorId] = [a].[Id]
            """);

    [Fact]
    [Trait("Requirement", "QRY-3")]
    public void Except()
        => AssertSql(
            nameof(Except),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a0].[Id]
            FROM (
                SELECT [a].[Id]
                FROM [Authors] AS [a]
                EXCEPT
                SELECT [b].[AuthorId] AS [Id]
                FROM [Books] AS [b]
                WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ) AS [a0]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Reverse()
        => AssertSql(
            nameof(Reverse),
            """
            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            ORDER BY [a].[Id] DESC
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void LeftJoin_projecting_a_nullable_key()
        => AssertSql(
            nameof(LeftJoin_projecting_a_nullable_key),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Name], CASE
                WHEN [b0].[Id] IS NULL THEN NULL
                ELSE [b0].[Id]
            END AS [BookId]
            FROM [Authors] AS [a]
            LEFT JOIN (
                SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
                FROM [Books] AS [b]
                WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ) AS [b0] ON [a].[Id] = [b0].[AuthorId]
            """);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public void ExecuteDelete_applies_filters()
        => AssertSql(
            nameof(ExecuteDelete_applies_filters),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 decimal(10,2) = 5.0;

            DELETE FROM [b]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[Price] < @__0;
            SELECT @@ROWCOUNT;
            """);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public void ExecuteDelete_with_navigation()
        => AssertSql(
            nameof(ExecuteDelete_with_navigation),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 nvarchar(100) = N'x';

            DELETE FROM [b]
            FROM [Books] AS [b]
            INNER JOIN [Authors] AS [a] ON [b].[AuthorId] = [a].[Id]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [a].[Name] = @__0;
            SELECT @@ROWCOUNT;
            """);

    [Fact]
    [Trait("Requirement", "QRY-12")]
    public void TagWith_line_breaks_and_comment_markers_stay_in_comments()
        => AssertSql(
            nameof(TagWith_line_breaks_and_comment_markers_stay_in_comments),
            """
            -- one
            -- two
            -- three * / four five

            SELECT [a].[Id]
            FROM [Authors] AS [a]
            """);

    [Fact]
    [Trait("Requirement", "QRY-12")]
    public void Parameter_declarations_escape_line_breaks()
        => AssertSql(
            nameof(Parameter_declarations_escape_line_breaks),
            """
            DECLARE @__multiLine_0 nvarchar(100) = N'a
            b */ c';

            SELECT [a].[Id]
            FROM [Authors] AS [a]
            WHERE [a].[Name] = @__multiLine_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-3")]
    public void Concat_keeps_constant_members_per_branch()
        => AssertSql(
            nameof(Concat_keeps_constant_members_per_branch),
            """
            DECLARE @__0 nvarchar(4000) = N'first';
            DECLARE @__1 nvarchar(4000) = N'second';

            SELECT [a1].[Id], [a1].[Kind]
            FROM (
                SELECT [a].[Id], @__0 AS [Kind]
                FROM [Authors] AS [a]
                WHERE [a].[Id] = 1
                UNION ALL
                SELECT [a0].[Id], @__1 AS [Kind]
                FROM [Authors] AS [a0]
                WHERE [a0].[Id] = 2
            ) AS [a1]
            """);

    [Fact]
    [Trait("Requirement", "VAL-5")]
    public void Conditional_of_converted_enum_compared_with_a_column()
        => AssertSql(
            nameof(Conditional_of_converted_enum_compared_with_a_column),
            """
            DECLARE @__kind_0 nvarchar(4000) = N'Workshop';

            SELECT [e].[Id]
            FROM [Events] AS [e]
            WHERE CASE
                WHEN DATEPART(year, [e].[Day]) > 2000 THEN N'Talk'
                ELSE @__kind_0
            END = [e].[Kind]
            """);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public void ExecuteUpdate_conditional_converted_enum()
        => AssertSql(
            nameof(ExecuteUpdate_conditional_converted_enum),
            """
            DECLARE @__kind_0 nvarchar(4000) = N'Workshop';

            UPDATE [e]
            SET [e].[Kind] = CASE
                WHEN DATEPART(year, [e].[Day]) > 2000 THEN N'Keynote'
                ELSE @__kind_0
            END
            FROM [Events] AS [e];
            SELECT @@ROWCOUNT;
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void OrderBy_nullable_comparison_is_null_safe()
        => AssertSql(
            nameof(OrderBy_nullable_comparison_is_null_safe),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ORDER BY CASE
                WHEN [b].[Pages] > 3 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END, [b].[Id]
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void GroupBy_nullable_comparison_is_null_safe()
        => AssertSql(
            nameof(GroupBy_nullable_comparison_is_null_safe),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT CASE
                WHEN [b].[Pages] > 3 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END AS [Key], COUNT(*) AS [Count]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            GROUP BY CASE
                WHEN [b].[Pages] > 3 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Projected_comparison_read_through_a_subquery()
        => AssertSql(
            nameof(Projected_comparison_read_through_a_subquery),
            """
            DECLARE @__p_0 int = 10;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b0].[Id], [b0].[Big]
            FROM (
                SELECT TOP(@__p_0) [b].[Id], CASE
                    WHEN [b].[Pages] > 3 THEN CAST(1 AS bit)
                    ELSE CAST(0 AS bit)
                END AS [Big]
                FROM [Books] AS [b]
                WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
                ORDER BY [b].[Id]
            ) AS [b0]
            WHERE [b0].[Id] > 0
            ORDER BY [b0].[Id]
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Conditional_with_a_nullable_comparison_result()
        => AssertSql(
            nameof(Conditional_with_a_nullable_comparison_result),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT CASE
                WHEN [b].[Id] > 2 THEN CASE
                    WHEN [b].[Pages] > 3 THEN CAST(1 AS bit)
                    ELSE CAST(0 AS bit)
                END
                ELSE CASE
                    WHEN [b].[IsAvailable] = CAST(1 AS bit) THEN CAST(1 AS bit)
                    ELSE CAST(0 AS bit)
                END
            END
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Comparison_of_two_predicates()
        => AssertSql(
            nameof(Comparison_of_two_predicates),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND CASE
                WHEN [b].[Id] > 1 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END = CASE
                WHEN [b].[Pages] > 3 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Predicates_not_equal()
        => AssertSql(
            nameof(Predicates_not_equal),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND CASE
                WHEN [b].[Id] > 1 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END <> CASE
                WHEN [b].[Pages] > 3 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Predicate_compared_with_a_nullable_bool_column()
        => AssertSql(
            nameof(Predicate_compared_with_a_nullable_bool_column),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND (CASE
                WHEN [b].[Pages] > 3 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END <> [b].[IsAvailable] OR [b].[IsAvailable] IS NULL)
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Nullable_bool_Value_as_a_predicate()
        => AssertSql(
            nameof(Nullable_bool_Value_as_a_predicate),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[IsAvailable] = CAST(1 AS bit) AND [b].[Id] > 1
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Not_of_nullable_bool_Value()
        => AssertSql(
            nameof(Not_of_nullable_bool_Value),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[IsAvailable] = CAST(0 AS bit)
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Not_of_nullable_bool_in_projection()
        => AssertSql(
            nameof(Not_of_nullable_bool_in_projection),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT ~[b].[IsAvailable]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Xor_of_bools()
        => AssertSql(
            nameof(Xor_of_bools),
            """
            SELECT [a].[Id]
            FROM [Authors] AS [a]
            WHERE [a].[IsActive] <> CASE
                WHEN [a].[Id] > 1 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END
            """);

    [Fact]
    [Trait("Requirement", "VAL-5")]
    public void Converted_bool_compared_with_a_bool_column()
        => AssertSql(
            nameof(Converted_bool_compared_with_a_bool_column),
            """
            SELECT [a].[Id]
            FROM [Authors] AS [a]
            WHERE CASE
                WHEN [a].[IsVip] = 1 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END = [a].[IsActive]
            """);

    [Fact]
    [Trait("Requirement", "VAL-5")]
    public void Converted_bool_compared_with_a_predicate()
        => AssertSql(
            nameof(Converted_bool_compared_with_a_predicate),
            """
            SELECT [a].[Id]
            FROM [Authors] AS [a]
            WHERE CASE
                WHEN [a].[IsVip] = 1 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END <> CASE
                WHEN [a].[Id] > 1 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void AddDays_and_AddHours_keep_fractions()
        => AssertSql(
            nameof(AddDays_and_AddHours_keep_fractions),
            """
            DECLARE @__days_0 float = 1.4E0;
            DECLARE @__cutoff_1 datetime2 = '2024-01-01T00:00:00.0000000';
            DECLARE @__hours_2 float = 2.5E0;
            DECLARE @__cutoff_3 datetime2 = '2024-01-01T00:00:00.0000000';
            DECLARE @__cutoff_4 datetime2 = '2024-01-01T00:00:00.0000000';
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND DATEADD(millisecond, CAST(ROUND((@__days_0 - ROUND(@__days_0, 0, 1)) * 86400000, 0) AS int), DATEADD(day, CAST(@__days_0 AS int), [b].[PublishedAt])) < @__cutoff_1 AND DATEADD(millisecond, CAST(ROUND((@__hours_2 - ROUND(@__hours_2, 0, 1)) * 3600000, 0) AS int), DATEADD(hour, CAST(@__hours_2 AS int), [b].[PublishedAt])) > @__cutoff_3 AND DATEADD(day, 2, [b].[PublishedAt]) > @__cutoff_4
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Equality_with_NaN_is_false_like_CSharp()
        => AssertSql(
            nameof(Equality_with_NaN_is_false_like_CSharp),
            """
            SELECT [a].[Id]
            FROM [Authors] AS [a]
            WHERE [a].[Id] > 0
            """);

    [Fact]
    [Trait("Requirement", "REL-5a")]
    public void Split_query_with_an_unordered_Take_orders_by_the_key()
        => AssertSql(
            nameof(Split_query_with_an_unordered_Take_orders_by_the_key),
            """
            DECLARE @__p_0 int = 2;

            SELECT [a0].[Id], [a0].[Name], [a0].[Country], [a0].[IsActive], [a0].[IsVip], [a0].[Rating], [a0].[Born], [a0].[Contact_Email], [a0].[Contact_Phone]
            FROM (
                SELECT TOP(@__p_0) [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
                FROM [Authors] AS [a]
                ORDER BY [a].[Id]
            ) AS [a0]
            ORDER BY [a0].[Id]

            DECLARE @__p_0 int = 2;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a0].[Id], [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM (
                SELECT TOP(@__p_0) [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
                FROM [Authors] AS [a]
                ORDER BY [a].[Id]
            ) AS [a0]
            INNER JOIN [Books] AS [b] ON [a0].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ORDER BY [a0].[Id], [b].[Id]
            """);

    [Fact]
    [Trait("Requirement", "REL-3")]
    public void Single_query_paged_include_breaks_ties_by_the_key()
        => AssertSql(
            nameof(Single_query_paged_include_breaks_ties_by_the_key),
            """
            DECLARE @__p_0 int = 1;
            DECLARE @__p_1 int = 2;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a0].[Id], [a0].[Name], [a0].[Country], [a0].[IsActive], [a0].[IsVip], [a0].[Rating], [a0].[Born], [a0].[Contact_Email], [a0].[Contact_Phone], [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM (
                SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
                FROM [Authors] AS [a]
                WHERE @__p_1 > 0
                ORDER BY [a].[Country], [a].[Id]
                OFFSET @__p_0 ROWS FETCH NEXT CASE
                    WHEN @__p_1 > 0 THEN @__p_1
                    ELSE 1
                END ROWS ONLY
            ) AS [a0]
            LEFT JOIN [Books] AS [b] ON [a0].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ORDER BY [a0].[Country], [a0].[Id], [b].[Id]
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void DateTime_UTC_literal()
        => AssertSql(
            nameof(DateTime_UTC_literal),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 datetime2 = '2020-01-01T00:00:00.0000000';

            SELECT [b].[Id]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[PublishedAt] > @__0
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Skip_and_Take_with_a_zero_count()
        => AssertSql(
            nameof(Skip_and_Take_with_a_zero_count),
            """
            DECLARE @__p_0 int = 2;
            DECLARE @__p_1 int = 0;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[Id]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND @__p_1 > 0
            ORDER BY [b].[Id]
            OFFSET @__p_0 ROWS FETCH NEXT CASE
                WHEN @__p_1 > 0 THEN @__p_1
                ELSE 1
            END ROWS ONLY
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Take_alone_with_a_zero_count()
        => AssertSql(
            nameof(Take_alone_with_a_zero_count),
            """
            DECLARE @__p_0 int = 0;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT TOP(@__p_0) [b].[Id]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ORDER BY [b].[Id]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void Count_over_Skip_and_Take_with_a_zero_count()
        => AssertSql(
            nameof(Count_over_Skip_and_Take_with_a_zero_count),
            """
            DECLARE @__p_0 int = 2;
            DECLARE @__p_1 int = 0;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT COUNT(*)
            FROM (
                SELECT [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
                FROM [Books] AS [b]
                WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND @__p_1 > 0
                ORDER BY [b].[Id]
                OFFSET @__p_0 ROWS FETCH NEXT CASE
                    WHEN @__p_1 > 0 THEN @__p_1
                    ELSE 1
                END ROWS ONLY
            ) AS [b0]
            """);

    [Fact]
    [Trait("Requirement", "REL-3")]
    public void Include_on_a_root_paged_with_Skip_and_Take()
        => AssertSql(
            nameof(Include_on_a_root_paged_with_Skip_and_Take),
            """
            DECLARE @__p_0 int = 2;
            DECLARE @__p_1 int = 0;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a0].[Id], [a0].[Name], [a0].[Country], [a0].[IsActive], [a0].[IsVip], [a0].[Rating], [a0].[Born], [a0].[Contact_Email], [a0].[Contact_Phone], [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM (
                SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
                FROM [Authors] AS [a]
                WHERE @__p_1 > 0
                ORDER BY [a].[Id]
                OFFSET @__p_0 ROWS FETCH NEXT CASE
                    WHEN @__p_1 > 0 THEN @__p_1
                    ELSE 1
                END ROWS ONLY
            ) AS [a0]
            LEFT JOIN [Books] AS [b] ON [a0].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ORDER BY [a0].[Id], [b].[Id]
            """);

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public void GroupBy_paged_with_Skip_and_Take()
        => AssertSql(
            nameof(GroupBy_paged_with_Skip_and_Take),
            """
            DECLARE @__p_0 int = 2;
            DECLARE @__p_1 int = 0;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [b].[AuthorId], COUNT(*) AS [Count]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            GROUP BY [b].[AuthorId]
            HAVING @__p_1 > 0
            ORDER BY [b].[AuthorId]
            OFFSET @__p_0 ROWS FETCH NEXT CASE
                WHEN @__p_1 > 0 THEN @__p_1
                ELSE 1
            END ROWS ONLY
            """);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public void ExecuteDelete_with_Skip_and_Take()
        => AssertSql(
            nameof(ExecuteDelete_with_Skip_and_Take),
            """
            DECLARE @__p_0 int = 2;
            DECLARE @__p_1 int = 0;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            DELETE FROM [b0]
            FROM [Books] AS [b0]
            WHERE [b0].[Id] IN (
                SELECT [b].[Id]
                FROM [Books] AS [b]
                WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND @__p_1 > 0
                ORDER BY [b].[Id]
                OFFSET @__p_0 ROWS FETCH NEXT CASE
                    WHEN @__p_1 > 0 THEN @__p_1
                    ELSE 1
                END ROWS ONLY
            );
            SELECT @@ROWCOUNT;
            """);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public void ExecuteUpdate_with_Skip_and_Take()
        => AssertSql(
            nameof(ExecuteUpdate_with_Skip_and_Take),
            """
            DECLARE @__p_0 int = 2;
            DECLARE @__p_1 int = 0;
            DECLARE @__Value_2 int = 1;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            UPDATE [b0]
            SET [b0].[Pages] = @__Value_2
            FROM [Books] AS [b0]
            WHERE [b0].[Id] IN (
                SELECT [b].[Id]
                FROM [Books] AS [b]
                WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND @__p_1 > 0
                ORDER BY [b].[Id]
                OFFSET @__p_0 ROWS FETCH NEXT CASE
                    WHEN @__p_1 > 0 THEN @__p_1
                    ELSE 1
                END ROWS ONLY
            );
            SELECT @@ROWCOUNT;
            """);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public void ExecuteDelete_with_Take_uses_a_key_subquery()
        => AssertSql(
            nameof(ExecuteDelete_with_Take_uses_a_key_subquery),
            """
            DECLARE @__p_0 int = 3;
            DECLARE @__ef_filter_TenantId_0 int = 1;

            DELETE FROM [b0]
            FROM [Books] AS [b0]
            WHERE [b0].[Id] IN (
                SELECT TOP(@__p_0) [b].[Id]
                FROM [Books] AS [b]
                WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
                ORDER BY [b].[Id]
            );
            SELECT @@ROWCOUNT;
            """);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public void ExecuteDelete_with_Take_on_a_composite_key()
        => AssertSql(
            nameof(ExecuteDelete_with_Take_on_a_composite_key),
            """
            DECLARE @__p_0 int = 3;

            DELETE FROM [b0]
            FROM [BookTags] AS [b0]
            WHERE EXISTS (
                SELECT 1
                FROM (
                    SELECT TOP(@__p_0) [b].[BookId], [b].[TagId]
                    FROM [BookTags] AS [b]
                    ORDER BY [b].[TagId]
                ) AS [b1]
                WHERE [b1].[BookId] = [b0].[BookId] AND [b1].[TagId] = [b0].[TagId]
            );
            SELECT @@ROWCOUNT;
            """);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public void ExecuteUpdate_with_value_and_expression()
        => AssertSql(
            nameof(ExecuteUpdate_with_value_and_expression),
            """
            DECLARE @__Value_0 decimal(10,2) = 9.5;
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 nvarchar(200) = N'!';

            UPDATE [b]
            SET [b].[Price] = @__Value_0, [b].[Title] = [b].[Title] + @__0
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[Pages] > 3;
            SELECT @@ROWCOUNT;
            """);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public void ExecuteUpdate_with_navigation()
        => AssertSql(
            nameof(ExecuteUpdate_with_navigation),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            UPDATE [b]
            SET [b].[Title] = [a].[Name]
            FROM [Books] AS [b]
            INNER JOIN [Authors] AS [a] ON [b].[AuthorId] = [a].[Id]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [a].[IsActive] = CAST(1 AS bit);
            SELECT @@ROWCOUNT;
            """);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public void ExecuteUpdate_complex_member_and_converted_value()
        => AssertSql(
            nameof(ExecuteUpdate_complex_member_and_converted_value),
            """
            DECLARE @__Value_0 nvarchar(4000) = NULL;
            DECLARE @__Value_1 int = 1;

            UPDATE [a]
            SET [a].[Contact_Email] = @__Value_0, [a].[IsVip] = @__Value_1
            FROM [Authors] AS [a];
            SELECT @@ROWCOUNT;
            """);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public void ExecuteUpdate_with_Take()
        => AssertSql(
            nameof(ExecuteUpdate_with_Take),
            """
            DECLARE @__p_0 int = 2;

            UPDATE [a0]
            SET [a0].[Rating] = [a0].[Rating] + 1E0
            FROM [Authors] AS [a0]
            WHERE [a0].[Id] IN (
                SELECT TOP(@__p_0) [a].[Id]
                FROM [Authors] AS [a]
                ORDER BY [a].[Name]
            );
            SELECT @@ROWCOUNT;
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Double_negated_inequality()
        => AssertSql(
            nameof(Double_negated_inequality),
            """
            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Country] = [a].[Name]
            """);

    [Fact]
    [Trait("Requirement", "VAL-5")]
    public void Converted_bool_negated_and_in_conditional_projection()
        => AssertSql(
            nameof(Converted_bool_negated_and_in_conditional_projection),
            """
            DECLARE @__0 nvarchar(4000) = N'vip';
            DECLARE @__1 nvarchar(4000) = N'regular';

            SELECT CASE
                WHEN [a].[IsVip] <> 1 THEN CAST(1 AS bit)
                ELSE CAST(0 AS bit)
            END AS [NotVip], CASE
                WHEN [a].[IsVip] = 1 THEN @__0
                ELSE @__1
            END AS [Label]
            FROM [Authors] AS [a]
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Contains_with_null_in_the_list_matches_null_rows()
        => AssertSql(
            nameof(Contains_with_null_in_the_list_matches_null_rows),
            """
            DECLARE @__withNull_0_0 nvarchar(4000) = N'PL';

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE ([a].[Country] IN (@__withNull_0_0) OR [a].[Country] IS NULL)
            """);

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public void Negated_Contains_with_null_in_the_list()
        => AssertSql(
            nameof(Negated_Contains_with_null_in_the_list),
            """
            DECLARE @__withNull_0_0 nvarchar(4000) = N'PL';

            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE ([a].[Country] NOT IN (@__withNull_0_0) AND [a].[Country] IS NOT NULL)
            """);

    [Fact]
    [Trait("Requirement", "QRY-9")]
    public void Contains_on_an_empty_list()
        => AssertSql(
            nameof(Contains_on_an_empty_list),
            """
            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE 0 = 1
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void DateTimeOffset_parameter()
        => AssertSql(
            nameof(DateTimeOffset_parameter),
            """
            DECLARE @__since_0 datetimeoffset = '2024-01-01T02:00:00.0000000+02:00';

            SELECT [r].[Id]
            FROM [Reviews] AS [r]
            WHERE [r].[CreatedAt] >= @__since_0
            """);

    [Fact]
    [Trait("Requirement", "VAL-1")]
    public void Complex_type_not_null()
        => AssertSql(
            nameof(Complex_type_not_null),
            """
            SELECT [a].[Id]
            FROM [Authors] AS [a]
            WHERE [a].[Contact_Email] IS NOT NULL OR [a].[Contact_Phone] IS NOT NULL
            """);

    [Fact]
    [Trait("Requirement", "REL-2")]
    public void Count_with_predicate_over_navigation()
        => AssertSql(
            nameof(Count_with_predicate_over_navigation),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;
            DECLARE @__0 decimal(10,2) = 10.0;

            SELECT (
                SELECT COUNT(*)
                FROM [Books] AS [b]
                WHERE [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[Price] > @__0
            )
            FROM [Authors] AS [a]
            """);

    [Fact]
    [Trait("Requirement", "REL-5a")]
    public void Split_query_with_ThenInclude()
        => AssertSql(
            nameof(Split_query_with_ThenInclude),
            """
            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            ORDER BY [a].[Id]

            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Id], [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Authors] AS [a]
            INNER JOIN [Books] AS [b] ON [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            ORDER BY [a].[Id], [b].[Id]

            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT [a].[Id], [b].[Id], [r].[Id], [r].[BookId], [r].[Stars], [r].[Comment], [r].[CreatedAt]
            FROM [Authors] AS [a]
            INNER JOIN [Books] AS [b] ON [a].[Id] = [b].[AuthorId] AND [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0
            INNER JOIN [Reviews] AS [r] ON [b].[Id] = [r].[BookId]
            ORDER BY [a].[Id], [b].[Id], [r].[Id]
            """);

    [Fact]
    [Trait("Requirement", "QRY-6")]
    public void FindAsync_shape_applies_filters()
        => AssertSql(
            nameof(FindAsync_shape_applies_filters),
            """
            DECLARE @__ef_filter_TenantId_0 int = 1;

            SELECT TOP(1) [b].[Id], [b].[AuthorId], [b].[Title], [b].[Price], [b].[Pages], [b].[IsAvailable], [b].[Genre], [b].[PublishedAt], [b].[IsDeleted], [b].[TenantId]
            FROM [Books] AS [b]
            WHERE [b].[IsDeleted] = CAST(0 AS bit) AND [b].[TenantId] = @__ef_filter_TenantId_0 AND [b].[Id] = 3
            """);

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void IsNullOrWhiteSpace()
        => AssertSql(
            nameof(IsNullOrWhiteSpace),
            """
            SELECT [a].[Id], [a].[Name], [a].[Country], [a].[IsActive], [a].[IsVip], [a].[Rating], [a].[Born], [a].[Contact_Email], [a].[Contact_Phone]
            FROM [Authors] AS [a]
            WHERE [a].[Country] IS NULL OR LTRIM(RTRIM([a].[Country])) = N''
            """);
}
