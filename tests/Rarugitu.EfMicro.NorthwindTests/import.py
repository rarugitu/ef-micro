#!/usr/bin/env python3
"""Imports EF Core's Northwind query tests (MIT) into Ported/. Usage: import.py <efcore checkout or download> <commit>

The files are copied with mechanical replacements only (namespaces, test attributes, context type), so a ported test can
be compared with its origin. Don't edit Ported/ by hand: change the replacements here, or the adapter in Adapter/.
"""
import pathlib
import re
import shutil
import sys

SPEC = "test/EFCore.Specification.Tests/"
QUERY = ["AggregateOperators", "AsNoTracking", "DbFunctions", "Functions", "GroupBy", "Include", "Join", "KeylessEntities",
         "Miscellaneous", "Navigations", "QueryFilters", "QueryTagging", "Select", "SetOperations", "Where"]
FILES = [f"Query/Northwind{n}QueryTestBase.cs" for n in QUERY] + [
    "Query/QueryTestBase.cs", "Query/FilteredQueryTestBase.cs", "Query/IQueryFixtureBase.cs", "Query/IFilteredQueryFixtureBase.cs",
    "Query/NorthwindQueryFixtureBase.cs", "Query/NorthwindQueryFiltersCustomizer.cs",
    "BulkUpdates/NorthwindBulkUpdatesTestBase.cs", "BulkUpdates/BulkUpdatesTestBase.cs", "BulkUpdates/IBulkUpdatesFixtureBase.cs",
    "BulkUpdates/NorthwindBulkUpdatesFixture.cs",
] + [f"TestUtilities/{n}.cs" for n in ["BulkUpdatesAsserter", "ExpectedFilteredInclude", "ExpectedInclude", "ExpectedQueryRewritingVisitor",
                                       "IExpectedInclude", "ISetSource", "QueryAsserter", "TestExtensions"]
] + [f"TestModels/Northwind/{n}.cs" for n in ["Customer", "CustomerQuery", "CustomerQueryWithQueryFilter", "Employee", "Order", "OrderDetail",
                                              "OrderQuery", "Product", "ProductQuery", "ProductView", "NorthwindContext", "NorthwindData",
                                              "NorthwindData.Objects"]]
REPLACE = [
    (r"\bMicrosoft\.EntityFrameworkCore\.TestModels\.Northwind\b", "Rarugitu.EfMicro.NorthwindTests.Model"),
    (r"\bMicrosoft\.EntityFrameworkCore\b", "Rarugitu.EfMicro.NorthwindTests"),
    (r"\bConditionalTheory\b", "Theory"),
    (r"\bConditionalFact\b", "Fact"),
    # EF Micro's own types.
    (r"\bDbContextOptions\b", "MicroContextOptions"),
    (r"\bPoolableDbContext\b", "MicroContext"),
    (r"\bDbContext\b", "MicroContext"),
    (r"\bDbSet<", "MicroSet<"),
    (r"\bEF\.Functions\.Like\(", "MicroFunctions.Like("),
    # The exception type is checked, not EF Core's exact message.
    (r"Assert\.Equal\((\s*)CoreStrings\.", r"EfMessages.AssertReplaced(\1CoreStrings."),
]

# Tests of features EF Micro leaves out by design (docs/PRD.md, docs/migrating-from-ef-core.md): {file: {test: reason}}.
# They are not in scope, so they count neither as passed nor as failed.
COMPILED = "compiled queries: EF Micro caches plans by query shape instead"
CONSTANT = "EF.Constant/EF.Parameter: no counterpart"
CONCURRENT = "EF Micro allows concurrent operations on one context (PRD CTX-4)"
TRACKING = "change tracking (PRD section 3, non-goals; section 11, Queries: identity resolution within a single query only)"
FINAL_GROUPBY = "GroupBy returning groups, a final GroupBy (PRD appendix A: later)"
EXCLUDE = {
    "Query/NorthwindGroupByQueryTestBase.cs": dict.fromkeys([
        "Final_GroupBy_TagWith", "Final_GroupBy_complex_key_entity", "Final_GroupBy_entity",
        "Final_GroupBy_multiple_properties_entity", "Final_GroupBy_nominal_type_entity", "Final_GroupBy_property_anonymous_type",
        "Final_GroupBy_property_anonymous_type_element_selector", "Final_GroupBy_property_entity",
        "Final_GroupBy_property_entity_Include_collection", "Final_GroupBy_property_entity_non_nullable",
        "Final_GroupBy_property_entity_projecting_collection", "Final_GroupBy_property_entity_projecting_collection_and_single_result",
        "Final_GroupBy_property_entity_projecting_collection_composed",
    ], FINAL_GROUPBY),
    "Query/NorthwindIncludeQueryTestBase.cs": dict.fromkeys([
        "Include_collection_dependent_already_tracked", "Include_collection_principal_already_tracked",
        "Include_reference_dependent_already_tracked",
    ], TRACKING),
    "Query/NorthwindSelectQueryTestBase.cs": dict.fromkeys([
        "Filtered_collection_projection_is_tracked", "Filtered_collection_projection_with_to_list_is_tracked",
    ], TRACKING),
    "Query/NorthwindMiscellaneousQueryTestBase.cs": {
        "Throws_on_concurrent_query_list": CONCURRENT,
        "Throws_on_concurrent_query_first": CONCURRENT,
        "Load_should_track_results": TRACKING,
    },
    "Query/NorthwindQueryFiltersQueryTestBase.cs": {"Compiled_query": COMPILED},
    "Query/NorthwindWhereQueryTestBase.cs": {
        "EF_Constant": CONSTANT,
        "EF_Constant_with_subtree": CONSTANT,
        "EF_Constant_does_not_parameterized_as_part_of_bigger_subtree": CONSTANT,
        "EF_Constant_with_non_evaluatable_argument_throws": CONSTANT,
        "EF_Parameter": CONSTANT,
        "EF_Parameter_with_subtree": CONSTANT,
        "EF_Parameter_does_not_parameterized_as_part_of_bigger_subtree": CONSTANT,
        "EF_Parameter_with_non_evaluatable_argument_throws": CONSTANT,
    },
}

# Parts of one file that have no counterpart in EF Micro: (file, pattern, replacement). Each must match.
FILE_REPLACE = [
    # A service-injecting constructor and a context property (EF service properties).
    ("TestModels/Northwind/Customer.cs", r"    // Custom ctor binding\n.*?=> CustomerID = customerID;\n\n", ""),
    ("TestModels/Northwind/Customer.cs", r"\[JsonIgnore, Newtonsoft\.Json\.JsonIgnore\]", "[NotMapped]"),
    # No schema creation, so no HasIndex.
    ("TestModels/Northwind/NorthwindContext.cs", r" *e\.HasIndex\([^\n]*\n", ""),
    # In a filter, outside the rewriting of test queries.
    ("TestModels/Northwind/NorthwindContext.cs", r'EF\.Property<short>\(od, "Quantity"\)', "od.Quantity"),
    # Warnings configuration.
    ("Query/NorthwindQueryFixtureBase.cs", r"    public override DbContextOptionsBuilder AddOptions.*\Z", "}\n"),
    ("TestModels/Northwind/NorthwindData.cs", r"    public static Task SeedAsync.*\Z", "}\n"),
    ("Query/NorthwindQueryFixtureBase.cs", r"    protected override Task SeedAsync.*?;\n\n", ""),
    # xunit.v3 has no Task<string> tests.
    ("Query/NorthwindWhereQueryTestBase.cs", r"async Task<string> Where_simple_closure", "async Task Where_simple_closure"),
    ("Query/NorthwindWhereQueryTestBase.cs", r"return (context\.Set<Customer>\(\)\.Where\(c => c\.City == city\)\.ToQueryString)", r"_ = \1"),
    ("Query/NorthwindMiscellaneousQueryTestBase.cs", r"\(\(IAsyncQueryProvider\)customerDbSet\.Provider\)", "customerDbSet.Provider"),
    # Log events.
    ("Query/NorthwindMiscellaneousQueryTestBase.cs", r" *(Assert\.Contains\(CoreEventId|Fixture\.ListLoggerFactory\.Log)[^\n]*\n", ""),
    # EF.Property becomes a member access.
    ("Query/QueryTestBase.cs", r"=> serverQueryExpression;", "=> new EfPropertyRewriter().Visit(serverQueryExpression);"),
    ("BulkUpdates/BulkUpdatesTestBase.cs", r"=> serverQueryExpression;", "=> new EfPropertyRewriter().Visit(serverQueryExpression);"),
    # Tracking modes: Adapter/ has a TrackingRewriter that does nothing.
    ("TestUtilities/QueryAsserter.cs", r"    private class TrackingRewriter.*\Z", "}\n"),
    # Writes are async-only (PRD WRT-8).
    ("TestUtilities/BulkUpdatesAsserter.cs", r"async\s*\? (await processedQuery\.Execute\w+Async\([^\n]*\))\s*: [^\n]*;", r"\1;"),
]


def without(text, test):
    """Removes a test method: from its attributes to the blank line before the next member."""
    pattern = r"    \[(?:(?!\n\n    \S).)*?\b" + test + r"\((?:(?!\n\n    \S).)*\n\n?"
    text, count = re.subn(pattern, "", text, flags=re.S)
    assert count == 1, (test, count)
    return text


def main(source, commit):
    source = pathlib.Path(source)
    target = pathlib.Path(__file__).resolve().parent / "Ported"
    shutil.rmtree(target, ignore_errors=True)
    for name in FILES:
        text = (source / SPEC / name).read_text(encoding="utf-8-sig").replace("\r\n", "\n")
        for pattern, value in REPLACE:
            text = re.sub(pattern, value, text)
        for file, pattern, value in FILE_REPLACE:
            if file == name:
                text, count = re.subn(pattern, value, text, flags=re.S)
                assert count, (name, pattern)
        for test in EXCLUDE.get(name, {}):
            text = without(text, test)
        header = f"// Ported from dotnet/efcore {commit[:12]} {SPEC}{name} by import.py. Do not edit.\n"
        out = target / name.replace("TestModels/Northwind/", "Model/")
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(header + text, encoding="utf-8")
    print(f"{len(FILES)} files")


main(*sys.argv[1:])
