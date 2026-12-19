using Rarugitu.EfMicro.NorthwindTests.Model;

namespace Rarugitu.EfMicro.NorthwindTests;

#nullable disable

// The tests of both providers. Overrides: ported tests where EF Core's own providers differ from the shared test, or where EF Micro
// differs by design. Each one checks what EF Micro does instead. Queries EF Micro should support but doesn't yet are in Gaps.cs.

public abstract partial class AggregateOperatorsTests<TFixture>(TFixture fixture) : NorthwindAggregateOperatorsQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
    // EF Core's relational providers reject these too.
    public override Task Average_no_data_subquery(bool async) => Rejected.With("the query returned NULL for", () => base.Average_no_data_subquery(async));
    public override Task Max_no_data_subquery(bool async) => Rejected.With("the query returned NULL for", () => base.Max_no_data_subquery(async));
    public override Task Min_no_data_subquery(bool async) => Rejected.With("the query returned NULL for", () => base.Min_no_data_subquery(async));

    public override Task Contains_over_keyless_entity_throws(bool async) => Rejected.With("these values cannot be compared in SQL", () => base.Contains_over_keyless_entity_throws(async));

    public override Task Last_when_no_order_by(bool async) => Rejected.With("'Last' needs an ordering", () => base.Last_when_no_order_by(async));
    public override Task LastOrDefault_when_no_order_by(bool async) => Rejected.With("'LastOrDefault' needs an ordering", () => base.LastOrDefault_when_no_order_by(async));

    public override Task Contains_with_local_anonymous_type_array_closure(bool async) => Rejected.With("expressions of kind 'New' are not supported", () => base.Contains_with_local_anonymous_type_array_closure(async));
    public override Task Contains_with_local_tuple_array_closure(bool async) => Rejected.With("expressions of kind 'New' are not supported", () => base.Contains_with_local_tuple_array_closure(async));
}

public abstract partial class AsNoTrackingTests<TFixture>(TFixture fixture) : NorthwindAsNoTrackingQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
}

public abstract partial class DbFunctionsTests<TFixture>(TFixture fixture) : NorthwindDbFunctionsQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
}

public abstract partial class FunctionsTests<TFixture>(TFixture fixture) : NorthwindFunctionsQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
}

public abstract partial class GroupByTests<TFixture>(TFixture fixture) : NorthwindGroupByQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
    // EF Core rejects a group in an intermediate projection. EF Micro translates it when only its key and aggregates are used.
    public override Task GroupBy_Property_Select_Average_with_group_enumerable_projected(bool async)
        => AssertQueryScalar(
            async,
            ss => ss.Set<Order>().Where(o => o.Customer.City != "London")
                .GroupBy(o => o.CustomerID, (k, es) => new { k, es })
                .Select(g => g.es.Average(int (o) => o.OrderID)));

    public override Task GroupBy_let_orderby_projection_with_coalesce_operation(bool async)
        => AssertQuery(
            async,
            ss => ss.Set<Customer>()
                .GroupBy(c => c.City)
                .Select(g => new { citiesCount = g.Count(), g })
                .OrderByDescending(x => x.citiesCount)
                .ThenBy(x => x.g.Key)
                .Select(x => new { Locality = x.g.Key ?? "Unknown", Count = x.citiesCount }));
}

public abstract partial class IncludeTests<TFixture>(TFixture fixture) : NorthwindIncludeQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
    // EF Core's relational providers reject these too.
    public override Task Include_collection_with_last_no_orderby(bool async) => Rejected.With("'Last' needs an ordering", () => base.Include_collection_with_last_no_orderby(async));
}

public abstract partial class JoinTests<TFixture>(TFixture fixture) : NorthwindJoinQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
}

public abstract partial class KeylessEntitiesTests<TFixture>(TFixture fixture) : NorthwindKeylessEntitiesQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
    // EF Core's relational providers reject these too.
    public override Task KeylessEntity_with_defining_query_and_correlated_collection(bool async) => Rejected.With("collections can only be loaded for results that have keys", () => base.KeylessEntity_with_defining_query_and_correlated_collection(async));
    public override Task KeylessEntity_with_included_navs_multi_level(bool async) => Rejected.With("collections can only be loaded for results that have keys", () => base.KeylessEntity_with_included_navs_multi_level(async));
}

public abstract partial class MiscellaneousTests<TFixture>(TFixture fixture) : NorthwindMiscellaneousQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
    // The query of a terminal operator can't be rewritten by EfPropertyRewriter, so EF.Property is a member access here.
    public override Task All_top_level_subquery_ef_property(bool async) => All_top_level_subquery(async);

    // Not NativeAOT-safe (PRD §11, "Not available").
    public override void Can_cast_CreateQuery_result_to_IQueryable_T_bug_1730()
        => Assert.Contains(
            "the non-generic IQueryProvider.CreateQuery(Expression) is not supported",
            Assert.Throws<NotSupportedException>(base.Can_cast_CreateQuery_result_to_IQueryable_T_bug_1730).Message);

    // A DateTime that no column types is a timestamptz on PostgreSQL, which takes only UTC values (as in Npgsql's provider for EF Core).
    public override Task Add_minutes_on_constant_value(bool async)
        => AssertQuery(
            async,
            ss => ss.Set<Order>().Where(c => c.OrderID < 10500)
                .OrderBy(o => o.OrderID)
                .Select(o => new { Test = new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(o.OrderID % 25) }),
            assertOrder: true,
            elementAsserter: (e, a) => AssertEqual(e.Test, a.Test));

    // EF Core rejects the comparison; EF Micro compares the composite key, where LINQ to Objects compares references.
    public override Task Entity_equality_through_subquery_composite_key(bool async)
        => AssertQuery(
            async,
            ss => ss.Set<Order>().Where(o => o.OrderDetails.FirstOrDefault() == new OrderDetail { OrderID = 10248, ProductID = 11 }),
            ss => ss.Set<Order>().Where(o => o.OrderID == 10248));

    // EF Core's relational providers reject these too.
    public override Task Client_code_unknown_method(bool async) => Rejected.With("has no SQL translation", () => base.Client_code_unknown_method(async));
    public override Task Max_on_empty_sequence_throws(bool async) => Rejected.With("the query returned NULL for", () => base.Max_on_empty_sequence_throws(async));
    public override Task Using_static_string_Equals_with_StringComparison_throws_informative_error(bool async) => Rejected.With("StringComparison argument", () => base.Using_static_string_Equals_with_StringComparison_throws_informative_error(async));
    public override Task Using_string_Equals_with_StringComparison_throws_informative_error(bool async) => Rejected.With("StringComparison argument", () => base.Using_string_Equals_with_StringComparison_throws_informative_error(async));

    // The same exception type as EF Core's, with EF Micro's own message.
    public override async Task Non_nullable_property_through_optional_navigation(bool async)
        => Assert.Contains(
            "the query returned NULL for 'Length' of the non-nullable type 'Int32'",
            (await Assert.ThrowsAsync<InvalidOperationException>(
                () => AssertQuery(async, ss => ss.Set<Customer>().Select(e => new { e.Region.Length })))).Message);

    // Unordered FirstOrDefault(): the database can return any order, so the subquery is ordered here.
    public override Task Entity_equality_orderby_subquery(bool async)
        => AssertQuery(
            async,
            ss => ss.Set<Customer>().Where(c => c.Orders.Any()).OrderBy(c => c.Orders.OrderBy(o => o.OrderID).FirstOrDefault()),
            ss => ss.Set<Customer>().Where(c => c.Orders.Any()).OrderBy(c => c.Orders.Min(o => o.OrderID)),
            assertOrder: true);

    // EF Core can't translate it; EF Micro compares the owners of the two collections.
    public override Task Collection_navigation_equality_rewrite_for_subquery(bool async)
        => AssertQuery(
            async,
            ss => ss.Set<Customer>().Where(c => c.CustomerID.StartsWith("A")
                && ss.Set<Order>().Where(o => o.OrderID < 10300).OrderBy(o => o.OrderID).FirstOrDefault().OrderDetails
                == ss.Set<Order>().Where(o => o.OrderID > 10500).OrderBy(o => o.OrderID).FirstOrDefault().OrderDetails),
            assertEmpty: true);
}

public abstract partial class NavigationsTests<TFixture>(TFixture fixture) : NorthwindNavigationsQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
    // EF Core's relational providers reject it too.
    public override Task Where_subquery_on_navigation_client_eval(bool async) => Rejected.With("ClientMethod' has no SQL translation", () => base.Where_subquery_on_navigation_client_eval(async));

    // EF Core can't compare the composite key of a subquery's entity; EF Micro does.
    public override Task Where_subquery_on_navigation(bool async)
        => AssertQuery(
            async,
            ss => from p in ss.Set<Product>()
                  where p.OrderDetails.Contains(
                      ss.Set<OrderDetail>().OrderByDescending(o => o.OrderID).ThenBy(o => o.ProductID)
                          .FirstOrDefault(orderDetail => orderDetail.Quantity == 1))
                  select p);

    public override Task Where_subquery_on_navigation2(bool async)
        => AssertQuery(
            async,
            ss => from p in ss.Set<Product>()
                  where p.OrderDetails.Contains(
                      ss.Set<OrderDetail>().OrderByDescending(o => o.OrderID).ThenBy(o => o.ProductID).FirstOrDefault())
                  select p);
}

public abstract partial class QueryFiltersTests<TFixture>(TFixture fixture) : NorthwindQueryFiltersQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NorthwindQueryFiltersCustomizer>, new()
{
}

public abstract partial class QueryTaggingTests<TFixture>(TFixture fixture) : NorthwindQueryTaggingQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
}

public abstract partial class SelectTests<TFixture>(TFixture fixture) : NorthwindSelectQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
    // EF Core rejects ordering by a constructor argument; EF Micro translates it. Ordered by Id too, as several customers share a city.
    public override Task Member_binding_after_ctor_arguments_fails_with_client_eval(bool async)
        => AssertQuery(
            async,
            ss => ss.Set<Customer>().Select(c => new CustomerListItem(c.CustomerID, c.City)).OrderBy(c => c.City).ThenBy(c => c.Id),
            assertOrder: true);

    // EF Core's relational providers reject these too.
    public override Task Reverse_without_explicit_ordering(bool async) => Rejected.With("Reverse needs an ordering", () => base.Reverse_without_explicit_ordering(async));
    public override Task Select_bool_closure_with_order_by_property_with_cast_to_nullable(bool async) => Rejected.With("has no SQL translation", () => base.Select_bool_closure_with_order_by_property_with_cast_to_nullable(async));

    // EF Core rejects the local list; EF Micro evaluates it on the client, which these tests allow (PRD QRY-8).
    public override Task VisitLambda_should_not_be_visited_trivially(bool async)
        => AssertQuery(
            async,
            ss =>
            {
                var orders = ss.Set<Order>().Where(o => o.CustomerID.StartsWith("A")).ToList();

                return ss.Set<Customer>()
                    .Select(c => new { Customer = c, HasOrder = orders.Any(o => o.CustomerID == c.CustomerID) });
            },
            elementSorter: e => e.Customer.CustomerID,
            elementAsserter: (e, a) =>
            {
                AssertEqual(e.Customer, a.Customer);
                AssertEqual(e.HasOrder, a.HasOrder);
            });
}

public abstract partial class SetOperationsTests<TFixture>(TFixture fixture) : NorthwindSetOperationsQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
    // EF Core's relational providers reject these too.
    public override Task Client_eval_Union_FirstOrDefault(bool async) => Rejected.With("this projection contains values computed on the client or collections", () => base.Client_eval_Union_FirstOrDefault(async));
    public override Task Collection_projection_before_set_operation_fails(bool async) => Rejected.With("this projection contains values computed on the client or collections", () => base.Collection_projection_before_set_operation_fails(async));
    public override Task Collection_projection_after_set_operation_fails_if_distinct(bool async) => Rejected.With("collections can only be loaded for results that have keys", () => base.Collection_projection_after_set_operation_fails_if_distinct(async));
}

public abstract partial class WhereTests<TFixture>(TFixture fixture) : NorthwindWhereQueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
    // EF Core's relational providers reject these too.
    public override Task Where_bool_client_side_negated(bool async) => Rejected.With("ClientFunc' has no SQL translation", () => base.Where_bool_client_side_negated(async));

    // EF Core's SQL Server provider rejects these too (dotnet/efcore#14672).
    public override Task Where_compare_tuple_constructed_equal(bool async) => Rejected.With("expressions of kind 'New' are not supported", () => base.Where_compare_tuple_constructed_equal(async));
    public override Task Where_compare_tuple_constructed_multi_value_equal(bool async) => Rejected.With("expressions of kind 'New' are not supported", () => base.Where_compare_tuple_constructed_multi_value_equal(async));
    public override Task Where_compare_tuple_constructed_multi_value_not_equal(bool async) => Rejected.With("expressions of kind 'New' are not supported", () => base.Where_compare_tuple_constructed_multi_value_not_equal(async));
    public override Task Where_compare_tuple_create_constructed_equal(bool async) => Rejected.With("'Tuple.Create' has no SQL translation", () => base.Where_compare_tuple_create_constructed_equal(async));
    public override Task Where_compare_tuple_create_constructed_multi_value_equal(bool async) => Rejected.With("'Tuple.Create' has no SQL translation", () => base.Where_compare_tuple_create_constructed_multi_value_equal(async));
    public override Task Where_compare_tuple_create_constructed_multi_value_not_equal(bool async) => Rejected.With("'Tuple.Create' has no SQL translation", () => base.Where_compare_tuple_create_constructed_multi_value_not_equal(async));

    // EF Micro compares anonymous objects member by member with both == and !=.
    public override Task Where_compare_constructed_multi_value_not_equal(bool async)
        => AssertQuery(
            async,
            ss => ss.Set<Customer>().Where(c => new { x = c.City, y = c.Country } != new { x = "London", y = "UK" }),
            ss => ss.Set<Customer>().Where(c => c.City != "London" || c.Country != "UK"));
}

public abstract partial class BulkUpdatesTests<TFixture>(TFixture fixture) : NorthwindBulkUpdatesTestBase<TFixture>(fixture)
    where TFixture : NorthwindBulkUpdatesFixture<NoopModelCustomizer>, new()
{
    // EF Core's relational providers reject these too.
    public override Task Delete_non_entity_projection(bool async) => Rejected.With("ExecuteDelete needs a query returning entities of one type", () => base.Delete_non_entity_projection(async));
    public override Task Delete_non_entity_projection_2(bool async) => Rejected.With("ExecuteDelete needs a query returning entities of one type", () => base.Delete_non_entity_projection_2(async));
    public override Task Delete_non_entity_projection_3(bool async) => Rejected.With("ExecuteDelete needs a query returning entities of one type", () => base.Delete_non_entity_projection_3(async));
    public override Task Update_multiple_tables_throws(bool async) => Rejected.With("ExecuteUpdate needs a query returning entities of one type", () => base.Update_multiple_tables_throws(async));
    public override Task Update_unmapped_property_throws(bool async) => Rejected.With("'Customer.IsLondon' is not a mapped property", () => base.Update_unmapped_property_throws(async));
    public override Task Update_with_invalid_lambda_in_set_property_throws(bool async) => Rejected.With("SetProperty must select a mapped property", () => base.Update_with_invalid_lambda_in_set_property_throws(async));
    public override Task Update_without_property_to_set_throws(bool async)
        => Rejected.With<ArgumentException>("ExecuteUpdateAsync needs at least one SetProperty call", () => base.Update_without_property_to_set_throws(async));

    // Without an ordering, the query that reads the rows back can return other rows than the update changed, so only the number
    // of rows is checked. Npgsql's EF Core provider skips both tests for this reason.
    public override Task Update_Where_Take_set_constant(bool async)
        => AssertUpdate(
            async,
            ss => ss.Set<Customer>().Where(c => c.CustomerID.StartsWith("F")).Take(4),
            e => e,
            s => s.SetProperty(c => c.ContactName, "Updated"),
            rowsAffectedCount: 4);

    public override Task Update_Where_Skip_Take_set_constant(bool async)
        => AssertUpdate(
            async,
            ss => ss.Set<Customer>().Where(c => c.CustomerID.StartsWith("F")).Skip(2).Take(4),
            e => e,
            s => s.SetProperty(c => c.ContactName, "Updated"),
            rowsAffectedCount: 4);

    // EfPropertyRewriter rewrites queries, not setters, so EF.Property is a member access here.
    public override Task Update_Where_set_constant_using_ef_property(bool async) => Update_Where_set_constant(async);
}
