using System.Data.Common;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Internal;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>Reads one column of the current row and stores it in a member of an instance being materialized.</summary>
internal abstract class ColumnSetter
{
    public abstract void Set(object instance, DbDataReader reader);

    /// <summary>
    /// A typed setter when the property has a generated accessor and its mapping reads with a standard typed getter
    /// (no boxing, no converter call); otherwise a setter that reads through the type mapping and the accessor.
    /// </summary>
    /// <param name="property">The property to set.</param>
    /// <param name="ordinal">The column's ordinal in the reader.</param>
    /// <param name="checkNull">
    /// Whether to test the column for NULL before reading. Columns of non-nullable properties are read without the test;
    /// if one is NULL after all, the reader throws and the materializer falls back to the checked path.
    /// </param>
    public static ColumnSetter Create(IProperty property, int ordinal, bool checkNull)
        => (property.Accessor as GeneratedPropertyAccessor)?.CreateColumnSetter(ordinal, property.TypeMapping, checkNull)
           ?? new Boxed(property, ordinal);

    /// <summary>The general path: the mapping's read (with converter) and <see cref="PropertyAccessor.SetValue"/>.</summary>
    private sealed class Boxed(IProperty property, int ordinal) : ColumnSetter
    {
        public override void Set(object instance, DbDataReader reader)
            => property.Accessor.SetValue(instance, EntityMaterializer.CheckNotNull(property, EntityMaterializer.ReadProperty(property, reader, ordinal)));
    }
}

/// <summary>Sets a member of a class through its generated setter.</summary>
internal sealed class TypedColumnSetter<TDeclaring, TProperty>(Action<TDeclaring, TProperty> setter, int ordinal, bool checkNull) : ColumnSetter
{
    public override void Set(object instance, DbDataReader reader)
        => setter((TDeclaring)instance, checkNull && reader.IsDBNull(ordinal) ? default! : ColumnReadException.Read<TProperty>(reader, ordinal));
}

/// <summary>Sets a member of a boxed struct in place through its generated setter.</summary>
internal sealed class TypedStructColumnSetter<TDeclaring, TProperty>(GeneratedRefSetter<TDeclaring, TProperty> setter, int ordinal, bool checkNull) : ColumnSetter
    where TDeclaring : struct
{
    public override void Set(object instance, DbDataReader reader)
        => setter(ref Unsafe.Unbox<TDeclaring>(instance), checkNull && reader.IsDBNull(ordinal) ? default! : ColumnReadException.Read<TProperty>(reader, ordinal));
}

/// <summary>
/// The provider's typed getter refused a column: Npgsql throws InvalidCastException for NULL, SqlClient SqlNullValueException,
/// and a column of another type can overflow. Its own type, so the same exceptions from user code are not taken for it (M-12).
/// </summary>
internal sealed class ColumnReadException(Exception inner) : Exception(null, inner)
{
    public static T Read<T>(DbDataReader reader, int ordinal)
    {
        try
        {
            return TypedReader<T>.Read(reader, ordinal);
        }
        catch (Exception e) when (e is InvalidCastException or OverflowException or System.Data.SqlTypes.SqlNullValueException)
        {
            throw new ColumnReadException(e);
        }
    }
}
