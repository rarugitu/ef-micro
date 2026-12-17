using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.SqlServer.Query;

/// <summary>T-SQL forms of LIKE escaping, string matching over columns and text conversion.</summary>
[Experimental("EFMICRO001")]
public class SqlServerSqlExpressionFactory(TypeMappingSource typeMappingSource) : SqlExpressionFactory(typeMappingSource)
{
    /// <summary>SQL Server LIKE also treats <c>[</c> as a wildcard (character ranges).</summary>
    protected override bool IsLikeWildcard(char c) => c is '%' or '_' or '[' or '\\';

    public override SqlExpression? LikeEscapeCharacter => Constant("\\", typeof(string));

    /// <summary><c>CHARINDEX(value, x) > 0 OR value LIKE N''</c>: an empty value is contained in every string.</summary>
    public override SqlExpression StringContains(SqlExpression instance, SqlExpression value)
        => OrElse(
            GreaterThan(Function("CHARINDEX", [value, instance], typeof(int)), Constant(0, typeof(int))),
            Like(value, Constant(string.Empty, typeof(string), value.TypeMapping)));

    public override SqlExpression StringStartsWith(SqlExpression instance, SqlExpression value)
        => Equal(Function("LEFT", [instance, Function("LEN", [value], typeof(int))], typeof(string), instance.TypeMapping), value);

    public override SqlExpression StringEndsWith(SqlExpression instance, SqlExpression value)
        => Equal(Function("RIGHT", [instance, Function("LEN", [value], typeof(int))], typeof(string), instance.TypeMapping), value);

    public override SqlExpression CharCode(SqlExpression operand, Type type)
        => Function("UNICODE", [operand], type, TypeMappingSource.GetMapping(typeof(int)));

    public override SqlExpression ToText(SqlExpression operand)
        => Convert(operand, typeof(string), TypeMappingSource.GetMapping(typeof(string)));
}
