using Rarugitu.EfMicro.NorthwindTests.Model;

namespace Rarugitu.EfMicro.NorthwindTests;

#nullable disable

// Overrides for SQL Server only; the shared ones are in Overrides.cs.

public class AggregateOperatorsSqlServerTests(SqlServerNorthwindFixture fixture) : AggregateOperatorsTests<SqlServerNorthwindFixture>(fixture)
{
    // (decimal)x is CAST(x AS decimal(38,18)) (S-3): it shows the digits a real holds beyond the 7 that .NET keeps.
    public override Task Type_casting_inside_sum(bool async)
        => AssertSum(
            async,
            ss => ss.Set<OrderDetail>().Select(x => (decimal)x.Discount),
            asserter: (expected, actual) => Assert.Equal(expected, actual, 5));
}

public class AsNoTrackingSqlServerTests(SqlServerNorthwindFixture fixture) : AsNoTrackingTests<SqlServerNorthwindFixture>(fixture);

public class DbFunctionsSqlServerTests(SqlServerNorthwindFixture fixture) : DbFunctionsTests<SqlServerNorthwindFixture>(fixture);

public class FunctionsSqlServerTests(SqlServerNorthwindFixture fixture) : FunctionsTests<SqlServerNorthwindFixture>(fixture);

public class GroupBySqlServerTests(SqlServerNorthwindFixture fixture) : GroupByTests<SqlServerNorthwindFixture>(fixture);

public class IncludeSqlServerTests(SqlServerNorthwindFixture fixture) : IncludeTests<SqlServerNorthwindFixture>(fixture);

public class JoinSqlServerTests(SqlServerNorthwindFixture fixture) : JoinTests<SqlServerNorthwindFixture>(fixture);

public class KeylessEntitiesSqlServerTests(SqlServerNorthwindFixture fixture) : KeylessEntitiesTests<SqlServerNorthwindFixture>(fixture);

public class MiscellaneousSqlServerTests(SqlServerNorthwindFixture fixture) : MiscellaneousTests<SqlServerNorthwindFixture>(fixture);

public class NavigationsSqlServerTests(SqlServerNorthwindFixture fixture) : NavigationsTests<SqlServerNorthwindFixture>(fixture);

public class QueryFiltersSqlServerTests(SqlServerFilteredFixture fixture) : QueryFiltersTests<SqlServerFilteredFixture>(fixture);

public class QueryTaggingSqlServerTests(SqlServerNorthwindFixture fixture) : QueryTaggingTests<SqlServerNorthwindFixture>(fixture);

public class SelectSqlServerTests(SqlServerNorthwindFixture fixture) : SelectTests<SqlServerNorthwindFixture>(fixture);

public class SetOperationsSqlServerTests(SqlServerNorthwindFixture fixture) : SetOperationsTests<SqlServerNorthwindFixture>(fixture);

public class WhereSqlServerTests(SqlServerNorthwindFixture fixture) : WhereTests<SqlServerNorthwindFixture>(fixture);

public class BulkUpdatesSqlServerTests(SqlServerBulkUpdatesFixture fixture) : BulkUpdatesTests<SqlServerBulkUpdatesFixture>(fixture);
