using System.Linq.Expressions;
using Rarugitu.EfMicro.AotSample.Model;
using Rarugitu.EfMicro.Internal;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.AotSample;

/// <summary>The model is built from generated code: accessors, constructors, nullability, configurations (§8).</summary>
internal sealed class ModelSection : ISampleSection
{
    public string Name => "Model building with generated code";

    public bool NeedsDatabase => false;

    public Task RunAsync(SampleRunner runner)
    {
        using var db = runner.CreateContext();
        runner.Check(db.Products is not null && db.Customers is not null && db.Orders is not null && db.Tags is not null && db.ProductTags is not null,
            "auto-property sets are initialized (init, private set, set, get-only)");

        foreach (var entityType in db.Model.EntityTypes)
        {
            CheckType(runner, entityType);
        }

        var product = db.Model.GetEntityType(typeof(Product));
        runner.Equal("catalog_products", product.TableName, "the discovered ProductConfiguration is applied");
        runner.Check(!product.FindProperty(nameof(Product.Name))!.IsNullable, "Product.Name is required (generated nullability; NullabilityInfoContext is off under AOT)");
        var address = db.Model.GetEntityType(typeof(Customer)).FindComplexProperty(nameof(Customer.Address))!.ComplexType;
        runner.Check(address.FindProperty(nameof(Address.PostCode))!.IsNullable, "Address.PostCode is nullable");
        runner.Equal(2, address.ConstructorBinding.Parameters.Count, "Address binds its record constructor");
        runner.Equal(2, db.Model.GetEntityType(typeof(Tag)).ConstructorBinding.Parameters.Count, "Tag binds its record constructor");
        return Task.CompletedTask;
    }

    private static void CheckType(SampleRunner runner, ITypeBase type)
    {
        foreach (var property in type.Properties)
        {
            runner.Check(property.Accessor is GeneratedPropertyAccessor, $"{type.DisplayName}.{property.Name} uses a generated accessor");
        }

        runner.Check(type.ConstructorBinding.Constructor is null, $"{type.DisplayName} is created by a generated factory");
        foreach (var complex in type.ComplexProperties)
        {
            runner.Check(complex.Accessor is GeneratedPropertyAccessor, $"{type.DisplayName}.{complex.Name} uses a generated accessor");
            CheckType(runner, complex.ComplexType);
        }
    }
}

/// <summary>
/// Compiler-built expression trees over decimals: the C# compiler leaves the operator method out, and
/// System.Linq.Expressions finds it by reflection, which EF Micro keeps working under NativeAOT.
/// </summary>
internal sealed class ExpressionTreeSection : ISampleSection
{
    public string Name => "Decimal operators in expression trees";

    public bool NeedsDatabase => false;

    public Task RunAsync(SampleRunner runner)
    {
        var limit = 10m;
        Expression<Func<Product, bool>> greater = p => p.Price > limit;
        Expression<Func<Product, bool>> arithmetic = p => p.Price * 2 + 1m >= limit && -p.Price < 0m && p.Price % 3 != 0m;
        Expression<Func<Order, bool>> equal = o => o.Total == limit || o.Total / 2 <= 1m;
        Expression<Func<Product, decimal>> subtract = p => p.Price - 1m;
        runner.Check(greater.Compile(preferInterpretation: true)(new Product { Name = "x", Price = 11m }), "interpreted decimal comparison");
        runner.Check(arithmetic.Body.NodeType == ExpressionType.AndAlso && equal.Body.NodeType == ExpressionType.OrElse, "decimal arithmetic trees");
        runner.Equal(4m, subtract.Compile(preferInterpretation: true)(new Product { Name = "x", Price = 5m }), "interpreted decimal subtraction");
        return Task.CompletedTask;
    }
}

/// <summary>Queries are translated without a database (ToQueryString).</summary>
internal sealed class QueryStringSection : ISampleSection
{
    public string Name => "SQL generation";

    public bool NeedsDatabase => false;

    public Task RunAsync(SampleRunner runner)
    {
        using var db = runner.CreateContext();
        var minPrice = 10m;
        var sql = db.Products.Where(p => p.Price > minPrice && p.IsActive).OrderBy(p => p.Name).Skip(5).Take(10).ToQueryString();
        Console.WriteLine(sql);
        var (table, price, paging) = SampleDatabase.IsSqlServer
            ? ("[aot_sample].[catalog_products]", "[price] >", "FETCH NEXT")
            : ("\"aot_sample\".\"catalog_products\"", "\"price\" >", "LIMIT");
        runner.Check(sql.Contains(table, StringComparison.Ordinal), "schema and configured table name");
        runner.Check(sql.Contains(price, StringComparison.Ordinal) && sql.Contains(paging, StringComparison.Ordinal), "decimal predicate and paging");
        return Task.CompletedTask;
    }
}

/// <summary>
/// Members of positional records that a query constructs are their constructor arguments; those of other classes are not
/// known. The records are recognized by reflection, for which the source generator keeps what trimming would remove.
/// </summary>
internal sealed class ConstructedRecordSection : ISampleSection
{
    public string Name => "Members of constructed records";

    public bool NeedsDatabase => false;

    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();
        var expected = db.Products.Where(p => p.Name == "Lamp").OrderBy(p => p.Id).Select(p => p.Id).ToQueryString();

        runner.Equal(expected, db.Products.Select(p => new PricedProduct(p.Id, p.Name, p.Price)).Where(r => r.Name == "Lamp").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString(), "positional record");
        runner.Equal(expected, db.Products.Select(p => new RankedProduct(p.Id, p.Name, p.Price, 1)).Where(r => r.Name == "Lamp").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString(), "inherited members");
        runner.Equal(expected, db.Products.Select(p => new OverridingRow(p.Id, p.Name)).Where(r => r.Name == "Lamp").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString(), "overridden member");
        runner.Equal(expected, db.Products.Select(p => new Keyed<int>(p.Id, p.Name)).Where(r => r.Name == "Lamp").OrderBy(r => r.Key).Select(r => r.Key).ToQueryString(), "generic record struct");
        runner.Equal(expected, db.Products.Select(p => new Private(p.Id, p.Name)).Where(r => r.Name == "Lamp").OrderBy(r => r.Id).Select(r => r.Id).ToQueryString(), "private nested record");
        runner.Equal(expected, db.Products.Select(p => new KeyValuePair<int, string>(p.Id, p.Name)).Where(r => r.Value == "Lamp").OrderBy(r => r.Key).Select(r => r.Key).ToQueryString(), "KeyValuePair");
        runner.Equal(expected, db.Products.Select(p => new ValueTuple<int, string>(p.Id, p.Name)).Where(r => r.Item2 == "Lamp").OrderBy(r => r.Item1).Select(r => r.Item1).ToQueryString(), "ValueTuple");
        runner.Check(db.Products.GroupBy(p => new Keyed<decimal>(p.Price, p.Name)).Select(g => g.Key.Name).ToQueryString().Contains("GROUP BY", StringComparison.Ordinal), "record as a grouping key");

        await RejectedAsync(() => db.Products.Select(p => new TrimmedRecord(p.Id, p.Name)).Where(r => r.Name == "Lamp").ToListAsync(), "TrimmedRecord.Name");
        await RejectedAsync(() => db.Products.Select(p => new TrimmedClass(p.Id, p.Name)).Where(r => r.Name == "Lamp").ToListAsync(), "TrimmedClass.Name");

        async Task RejectedAsync(Func<Task> query, string member)
        {
            var error = await runner.ThrowsAsync<InvalidOperationException>(query, $"{member} throws");
            runner.Check(error?.Message.Contains($"the value of '{member}' is not known", StringComparison.Ordinal) == true, $"the error names {member}");
        }
    }

    private sealed record Private(int Id, string Name);
}
