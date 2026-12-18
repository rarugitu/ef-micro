using Rarugitu.EfMicro.NorthwindTests.Model;

namespace Rarugitu.EfMicro.NorthwindTests;

#nullable disable

// Overrides for PostgreSQL only; the shared ones are in Overrides.cs.

public class AggregateOperatorsPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : AggregateOperatorsTests<PostgreSqlNorthwindFixture>(fixture);

public class AsNoTrackingPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : AsNoTrackingTests<PostgreSqlNorthwindFixture>(fixture);

public class DbFunctionsPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : DbFunctionsTests<PostgreSqlNorthwindFixture>(fixture)
{
    // LIKE is case-sensitive on PostgreSQL (PRD §11, providers.md). Npgsql's EF Core provider overrides this test in the same way.
    public override Task Like_literal(bool async)
        => AssertCount(
            async,
            ss => ss.Set<Customer>(),
            ss => ss.Set<Customer>(),
            c => MicroFunctions.Like(c.ContactName, "%M%"),
            c => c.ContactName.Contains("M"));
}

public class FunctionsPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : FunctionsTests<PostgreSqlNorthwindFixture>(fixture);

public class GroupByPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : GroupByTests<PostgreSqlNorthwindFixture>(fixture);

public class IncludePostgreSqlTests(PostgreSqlNorthwindFixture fixture) : IncludeTests<PostgreSqlNorthwindFixture>(fixture);

public class JoinPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : JoinTests<PostgreSqlNorthwindFixture>(fixture);

public class KeylessEntitiesPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : KeylessEntitiesTests<PostgreSqlNorthwindFixture>(fixture);

public class MiscellaneousPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : MiscellaneousTests<PostgreSqlNorthwindFixture>(fixture)
{
    // PostgreSQL stores microseconds. Npgsql's EF Core provider rejects the query too.
    public override Task Where_nanosecond_and_microsecond_component(bool async) => Rejected.With("'DateTime.Nanosecond' has no SQL translation", () => base.Where_nanosecond_and_microsecond_component(async));
}

public class NavigationsPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : NavigationsTests<PostgreSqlNorthwindFixture>(fixture);

public class QueryFiltersPostgreSqlTests(PostgreSqlFilteredFixture fixture) : QueryFiltersTests<PostgreSqlFilteredFixture>(fixture);

public class QueryTaggingPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : QueryTaggingTests<PostgreSqlNorthwindFixture>(fixture);

public class SelectPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : SelectTests<PostgreSqlNorthwindFixture>(fixture);

public class SetOperationsPostgreSqlTests(PostgreSqlNorthwindFixture fixture) : SetOperationsTests<PostgreSqlNorthwindFixture>(fixture)
{
    // PostgreSQL sorts NULL last (PRD §11), so Skip(1) skips the only customer in Berlin.
    public override Task Select_Union_different_fields_in_anonymous_with_subquery(bool async)
        => AssertQuery(
            async,
            ss => ss.Set<Customer>()
                .Where(c => c.City == "Berlin")
                .Select(c => new { Foo = c.City, Customer = c })
                .Union(ss.Set<Customer>().Where(c => c.City == "London").Select(c => new { Foo = c.Region, Customer = c }))
                .OrderBy(x => x.Foo)
                .Skip(1)
                .Take(10)
                .Where(x => x.Foo == "Berlin"),
            ss => ss.Set<Customer>()
                .Where(c => c.City == "Berlin")
                .Select(c => new { Foo = c.City, Customer = c })
                .Union(ss.Set<Customer>().Where(c => c.City == "London").Select(c => new { Foo = c.Region, Customer = c }))
                .OrderBy(x => x.Foo == null)
                .ThenBy(x => x.Foo)
                .Skip(1)
                .Take(10)
                .Where(x => x.Foo == "Berlin"),
            assertEmpty: true);
}

public class WherePostgreSqlTests(PostgreSqlNorthwindFixture fixture) : WhereTests<PostgreSqlNorthwindFixture>(fixture);

public class BulkUpdatesPostgreSqlTests(PostgreSqlBulkUpdatesFixture fixture) : BulkUpdatesTests<PostgreSqlBulkUpdatesFixture>(fixture);
