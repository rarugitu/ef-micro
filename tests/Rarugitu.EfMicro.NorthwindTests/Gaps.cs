using Rarugitu.EfMicro.NorthwindTests.Model;

namespace Rarugitu.EfMicro.NorthwindTests;

#nullable disable

// Queries of EF Core's tests that EF Micro doesn't translate yet. They count as not passing: each one is skipped with its reason
// after checking that EF Micro still rejects it. A gap that is closed fails here, so the entry gets removed.

public abstract partial class GroupByTests<TFixture>
{
    public override Task AsEnumerable_in_subquery_for_GroupBy(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.AsEnumerable_in_subquery_for_GroupBy(async));

    public override Task GroupBy_Shadow(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.GroupBy_Shadow(async));

    public override Task GroupBy_Shadow2(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.GroupBy_Shadow2(async));

    public override Task GroupBy_Shadow3(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.GroupBy_Shadow3(async));

    public override Task GroupBy_complex_key_without_aggregate(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.GroupBy_complex_key_without_aggregate(async));

    public override Task GroupBy_select_grouping_array(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.GroupBy_select_grouping_array(async));

    public override Task GroupBy_select_grouping_composed_list(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.GroupBy_select_grouping_composed_list(async));

    public override Task GroupBy_select_grouping_composed_list_2(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.GroupBy_select_grouping_composed_list_2(async));

    public override Task GroupBy_select_grouping_list(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.GroupBy_select_grouping_list(async));

    public override Task GroupBy_selecting_grouping_key_list(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.GroupBy_selecting_grouping_key_list(async));
}

public abstract partial class IncludeTests<TFixture>
{
    public override Task Include_collection_GroupBy_Select(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Include_collection_GroupBy_Select(async));

    public override Task Include_collection_Join_GroupBy_Select(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Include_collection_Join_GroupBy_Select(async));

    public override Task Include_collection_SelectMany_GroupBy_Select(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Include_collection_SelectMany_GroupBy_Select(async));

    public override Task Include_reference_GroupBy_Select(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Include_reference_GroupBy_Select(async));

    public override Task Include_reference_Join_GroupBy_Select(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Include_reference_Join_GroupBy_Select(async));

    public override Task Include_reference_SelectMany_GroupBy_Select(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Include_reference_SelectMany_GroupBy_Select(async));

    public override Task Join_Include_collection_GroupBy_Select(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Join_Include_collection_GroupBy_Select(async));

    public override Task Join_Include_reference_GroupBy_Select(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Join_Include_reference_GroupBy_Select(async));

    public override Task SelectMany_Include_collection_GroupBy_Select(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.SelectMany_Include_collection_GroupBy_Select(async));

    public override Task SelectMany_Include_reference_GroupBy_Select(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.SelectMany_Include_reference_GroupBy_Select(async));
}

public abstract partial class JoinTests<TFixture>
{
    public override Task Join_local_collection_int_closure_is_cached_correctly(bool async) => Gap.Open("a local collection as a query source", () => base.Join_local_collection_int_closure_is_cached_correctly(async));
}

public abstract partial class MiscellaneousTests<TFixture>
{
    public override Task Query_expression_with_to_string_and_contains(bool async) => Gap.Open("ToString() of a converted number", () => base.Query_expression_with_to_string_and_contains(async));

    public override Task Shaper_command_caching_when_parameter_names_different(bool async) => Gap.Open("a client method over a whole query", () => base.Shaper_command_caching_when_parameter_names_different(async));

    public override Task Inner_parameter_in_nested_lambdas_gets_preserved(bool async) => Gap.Open("a constructed object inside an expression", () => base.Inner_parameter_in_nested_lambdas_gets_preserved(async));

    public override Task Complex_query_with_repeated_query_model_compiles_correctly(bool async) => Gap.Open("a local collection as a query source", () => base.Complex_query_with_repeated_query_model_compiles_correctly(async));

    public override Task Subquery_with_navigation_inside_inline_collection(bool async) => Gap.Open("a local collection as a query source", () => base.Subquery_with_navigation_inside_inline_collection(async));

    public override Task AsEnumerable_over_string(bool async) => Gap.Open("a string as a sequence of characters", () => base.AsEnumerable_over_string(async));

    public override Task ToArray_over_string(bool async) => Gap.Open("a string as a sequence of characters", () => base.ToArray_over_string(async));

    public override Task ToList_over_string(bool async) => Gap.Open("a string as a sequence of characters", () => base.ToList_over_string(async));

    public override Task Add_minutes_on_constant_value(bool async) => Gap.Open("date arithmetic on a constant", () => base.Add_minutes_on_constant_value(async));

    public override Task Cast_results_to_object(bool async) => Gap.Open("values typed as object", () => base.Cast_results_to_object(async));

    public override Task Take_with_single_select_many(bool async) => Gap.Open("values typed as object", () => base.Take_with_single_select_many(async));
}

public abstract partial class NavigationsTests<TFixture>
{
    public override Task Collection_select_nav_prop_all_client(bool async) => Gap.Unmapped("an unmapped property in the final projection reads as its default, where EF Core rejects it or loads it", () => base.Collection_select_nav_prop_all_client(async));
}

public abstract partial class SelectTests<TFixture>
{
    public override Task List_from_result_of_single_result_3(bool async) => Gap.Open("a collection of a single result", () => base.List_from_result_of_single_result_3(async));

    public override Task Projecting_nullable_struct(bool async) => Gap.Open("a constructed object inside an expression", () => base.Projecting_nullable_struct(async));

    public override Task Projection_custom_type_in_both_sides_of_ternary(bool async) => Gap.Open("a constructed object inside an expression", () => base.Projection_custom_type_in_both_sides_of_ternary(async));

    public override Task SelectMany_with_collection_being_correlated_subquery_which_references_non_mapped_properties_from_inner_and_outer_entity(bool async) => Gap.Unmapped("an unmapped property in the final projection reads as its default, where EF Core rejects it or loads it", () => base.SelectMany_with_collection_being_correlated_subquery_which_references_non_mapped_properties_from_inner_and_outer_entity(async));
}

public abstract partial class SetOperationsTests<TFixture>
{
    public override Task Union_Select_scalar(bool async) => Gap.Open("values typed as object", () => base.Union_Select_scalar(async));
}

public abstract partial class WhereTests<TFixture>
{
    public override Task GetType_on_non_hierarchy1(bool async) => Gap.Open("GetType() on an entity", () => base.GetType_on_non_hierarchy1(async));

    public override Task GetType_on_non_hierarchy2(bool async) => Gap.Open("GetType() on an entity", () => base.GetType_on_non_hierarchy2(async));

    public override Task GetType_on_non_hierarchy3(bool async) => Gap.Open("GetType() on an entity", () => base.GetType_on_non_hierarchy3(async));

    public override Task GetType_on_non_hierarchy4(bool async) => Gap.Open("GetType() on an entity", () => base.GetType_on_non_hierarchy4(async));

    public override Task Interface_casting_though_generic_method(bool async) => Gap.Open("a constructed object inside an expression", () => base.Interface_casting_though_generic_method(async));
}

public abstract partial class BulkUpdatesTests<TFixture>
{
    public override Task Update_Where_Join_set_property_from_joined_single_result_scalar(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_Where_Join_set_property_from_joined_single_result_scalar(async));

    public override Task Update_Where_Join_set_property_from_joined_single_result_table(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_Where_Join_set_property_from_joined_single_result_table(async));

    public override Task Update_Where_Join_set_property_from_joined_table(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_Where_Join_set_property_from_joined_table(async));

    public override Task Update_Where_using_navigation_2_set_constant(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_Where_using_navigation_2_set_constant(async));

    public override Task Update_with_LeftJoin(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_LeftJoin(async));

    public override Task Update_with_LeftJoin_via_flattened_GroupJoin(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_LeftJoin_via_flattened_GroupJoin(async));

    public override Task Update_with_PK_pushdown_and_join_and_multiple_setters(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_PK_pushdown_and_join_and_multiple_setters(async));

    public override Task Update_with_RightJoin(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_RightJoin(async));

    public override Task Update_with_cross_apply_set_constant(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_cross_apply_set_constant(async));

    public override Task Update_with_cross_join_cross_apply_set_constant(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_cross_join_cross_apply_set_constant(async));

    public override Task Update_with_cross_join_left_join_set_constant(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_cross_join_left_join_set_constant(async));

    public override Task Update_with_cross_join_outer_apply_set_constant(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_cross_join_outer_apply_set_constant(async));

    public override Task Update_with_cross_join_set_constant(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_cross_join_set_constant(async));

    public override Task Update_with_join_set_constant(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_join_set_constant(async));

    public override Task Update_with_outer_apply_set_constant(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_outer_apply_set_constant(async));

    public override Task Update_with_two_inner_joins(bool async) => Gap.Open("ExecuteUpdate over a projection of several entities", () => base.Update_with_two_inner_joins(async));

    public override Task Delete_Where_predicate_with_GroupBy_aggregate(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Delete_Where_predicate_with_GroupBy_aggregate(async));

    public override Task Delete_Where_predicate_with_GroupBy_aggregate_2(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Delete_Where_predicate_with_GroupBy_aggregate_2(async));

    public override Task Update_Where_GroupBy_First_set_constant(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Update_Where_GroupBy_First_set_constant(async));

    public override Task Update_Where_GroupBy_First_set_constant_3(bool async) => Gap.Open("elements of a group (only its key and aggregates are translated)", () => base.Update_Where_GroupBy_First_set_constant_3(async));
}
