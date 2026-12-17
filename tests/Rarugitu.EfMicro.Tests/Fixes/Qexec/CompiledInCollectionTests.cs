using Rarugitu.EfMicro.Query.Execution;

namespace Rarugitu.EfMicro.Tests.Fixes.Qexec;

/// <summary>
/// G-2: collections of common value types are compiled in (direct generic instantiations), so NativeAOT can create them
/// for query expressions the source generator never sees; other value types come from generated registrations.
/// </summary>
public class CompiledInCollectionTests
{
    public static TheoryData<Type> CommonTypes => new()
    {
        typeof(bool), typeof(byte), typeof(short), typeof(int), typeof(long), typeof(float), typeof(double), typeof(decimal), typeof(Guid),
        typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan), typeof(char),
    };

    [Theory]
    [MemberData(nameof(CommonTypes))]
    public void Common_value_types_and_their_nullable_forms_are_compiled_in(Type type)
    {
        foreach (var element in new[] { type, typeof(Nullable<>).MakeGenericType(type) })
        {
            Assert.True(CollectionFactory.IsCompiledIn(element), element.Name);
            Assert.IsType(typeof(List<>).MakeGenericType(element), CollectionFactory.For(typeof(List<>).MakeGenericType(element), element).Create());
            Assert.IsType(typeof(HashSet<>).MakeGenericType(element), CollectionFactory.For(typeof(ISet<>).MakeGenericType(element), element).Create());
        }
    }

    [Fact]
    public void Compiled_in_collections_add_elements_including_null()
    {
        var accessor = CollectionFactory.For(typeof(List<long?>), typeof(long?));
        var list = accessor.Create();
        accessor.Add(list, 5L);
        accessor.Add(list, null);
        Assert.Equal([5L, null], (List<long?>)list);
    }

    [Fact]
    public void Enums_and_user_structs_are_not_compiled_in()
    {
        Assert.False(CollectionFactory.IsCompiledIn(typeof(DayOfWeek)));
        Assert.False(CollectionFactory.IsCompiledIn(typeof(QxcPoint)));
        Assert.False(CollectionFactory.IsCompiledIn(typeof(string)));
    }
}

public readonly record struct QxcPoint(int X, int Y);
