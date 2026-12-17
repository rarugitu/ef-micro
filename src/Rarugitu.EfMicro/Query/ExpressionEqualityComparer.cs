using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// Structural equality for parameterized query expressions, the plan cache key (QRY-10). Constants compare by value
/// (<see cref="ConstantValueEquality"/>: also by a DateTime's Kind, a DateTimeOffset's offset and a decimal's scale),
/// lambda parameters by position in their lambda, and extension nodes by their own <c>Equals</c>.
/// </summary>
internal sealed class ExpressionEqualityComparer : IEqualityComparer<Expression>
{
    public static readonly ExpressionEqualityComparer Instance = new();

    public int GetHashCode(Expression obj)
    {
        var hash = new HashCode();
        AddHash(ref hash, obj);
        return hash.ToHashCode();
    }

    public bool Equals(Expression? x, Expression? y) => new Comparison().Compare(x, y);

    private static void AddHash(ref HashCode hash, Expression? node)
    {
        if (node is null)
        {
            hash.Add(0);
            return;
        }

        hash.Add(node.NodeType);
        hash.Add(node.Type);
        switch (node)
        {
            case BinaryExpression b:
                AddHash(ref hash, b.Left);
                AddHash(ref hash, b.Right);
                hash.Add(b.Method);
                break;
            case UnaryExpression u:
                AddHash(ref hash, u.Operand);
                hash.Add(u.Method);
                break;
            case ConstantExpression c:
                hash.Add(c.Value is null or System.Collections.IEnumerable and not string ? 0 : ConstantValueEquality.Hash(c.Value));
                break;
            case ParameterExpression:
                // Parameters compare by position within their lambda, so only the type (already added) is hashed.
                break;
            case MemberExpression m:
                hash.Add(m.Member);
                AddHash(ref hash, m.Expression);
                break;
            case MethodCallExpression mc:
                hash.Add(mc.Method);
                AddHash(ref hash, mc.Object);
                foreach (var argument in mc.Arguments)
                {
                    AddHash(ref hash, argument);
                }

                break;
            case LambdaExpression l:
                AddHash(ref hash, l.Body);
                hash.Add(l.Parameters.Count);
                break;
            case NewExpression n:
                hash.Add(n.Constructor);
                foreach (var argument in n.Arguments)
                {
                    AddHash(ref hash, argument);
                }

                break;
            case MemberInitExpression mi:
                AddHash(ref hash, mi.NewExpression);
                hash.Add(mi.Bindings.Count);
                break;
            case ConditionalExpression cond:
                AddHash(ref hash, cond.Test);
                AddHash(ref hash, cond.IfTrue);
                AddHash(ref hash, cond.IfFalse);
                break;
            case NewArrayExpression na:
                foreach (var expression in na.Expressions)
                {
                    AddHash(ref hash, expression);
                }

                break;
            case TypeBinaryExpression tb:
                hash.Add(tb.TypeOperand);
                AddHash(ref hash, tb.Expression);
                break;
            case InvocationExpression inv:
                AddHash(ref hash, inv.Expression);
                hash.Add(inv.Arguments.Count);
                break;
            default:
                if (node.NodeType == ExpressionType.Extension)
                {
                    hash.Add(node.GetHashCode());
                }

                break;
        }
    }

    private sealed class Comparison
    {
        private List<(ParameterExpression X, ParameterExpression Y)>? _parameterScope;

        public bool Compare(Expression? x, Expression? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }

            if (x is null || y is null || x.NodeType != y.NodeType || x.Type != y.Type)
            {
                return false;
            }

            return (x, y) switch
            {
                (BinaryExpression a, BinaryExpression b) => a.Method == b.Method && a.IsLiftedToNull == b.IsLiftedToNull
                                                            && Compare(a.Left, b.Left) && Compare(a.Right, b.Right) && Compare(a.Conversion, b.Conversion),
                (UnaryExpression a, UnaryExpression b) => a.Method == b.Method && Compare(a.Operand, b.Operand),
                (ConstantExpression a, ConstantExpression b) => CompareConstants(a.Value, b.Value),
                (ParameterExpression a, ParameterExpression b) => CompareParameters(a, b),
                (MemberExpression a, MemberExpression b) => a.Member == b.Member && Compare(a.Expression, b.Expression),
                (MethodCallExpression a, MethodCallExpression b) => a.Method == b.Method && Compare(a.Object, b.Object) && CompareList(a.Arguments, b.Arguments),
                (LambdaExpression a, LambdaExpression b) => CompareLambdas(a, b),
                (NewExpression a, NewExpression b) => a.Constructor == b.Constructor && CompareList(a.Arguments, b.Arguments) && CompareMembers(a.Members, b.Members),
                (MemberInitExpression a, MemberInitExpression b) => Compare(a.NewExpression, b.NewExpression) && CompareBindings(a.Bindings, b.Bindings),
                (ListInitExpression a, ListInitExpression b) => Compare(a.NewExpression, b.NewExpression) && CompareInitializers(a.Initializers, b.Initializers),
                (ConditionalExpression a, ConditionalExpression b) => Compare(a.Test, b.Test) && Compare(a.IfTrue, b.IfTrue) && Compare(a.IfFalse, b.IfFalse),
                (NewArrayExpression a, NewArrayExpression b) => CompareList(a.Expressions, b.Expressions),
                (TypeBinaryExpression a, TypeBinaryExpression b) => a.TypeOperand == b.TypeOperand && Compare(a.Expression, b.Expression),
                (InvocationExpression a, InvocationExpression b) => Compare(a.Expression, b.Expression) && CompareList(a.Arguments, b.Arguments),
                (IndexExpression a, IndexExpression b) => a.Indexer == b.Indexer && Compare(a.Object, b.Object) && CompareList(a.Arguments, b.Arguments),
                (DefaultExpression, DefaultExpression) => true,
                _ when x.NodeType == ExpressionType.Extension => x.Equals(y),
                _ => false,
            };
        }

        private static bool CompareConstants(object? a, object? b)
        {
            if (a is null || b is null)
            {
                return a is null && b is null;
            }

            if (a is IEnumerable<string> x && b is IEnumerable<string> y)
            {
                // IgnoreQueryFilters(names): names are part of the query shape.
                return x.SequenceEqual(y);
            }

            if (a is System.Collections.IEnumerable and not string)
            {
                return ReferenceEquals(a, b);
            }

            return ConstantValueEquality.Equal(a, b);
        }

        private bool CompareParameters(ParameterExpression a, ParameterExpression b)
        {
            if (_parameterScope is not null)
            {
                foreach (var (x, y) in _parameterScope)
                {
                    if (x == a)
                    {
                        return y == b;
                    }
                }
            }

            return a.Name == b.Name;
        }

        private bool CompareLambdas(LambdaExpression a, LambdaExpression b)
        {
            if (a.Parameters.Count != b.Parameters.Count)
            {
                return false;
            }

            _parameterScope ??= [];
            var count = _parameterScope.Count;
            for (var i = 0; i < a.Parameters.Count; i++)
            {
                if (a.Parameters[i].Type != b.Parameters[i].Type)
                {
                    return false;
                }

                _parameterScope.Add((a.Parameters[i], b.Parameters[i]));
            }

            try
            {
                return Compare(a.Body, b.Body);
            }
            finally
            {
                _parameterScope.RemoveRange(count, _parameterScope.Count - count);
            }
        }

        private bool CompareList(IReadOnlyList<Expression> a, IReadOnlyList<Expression> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }

            for (var i = 0; i < a.Count; i++)
            {
                if (!Compare(a[i], b[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool CompareMembers(IReadOnlyList<System.Reflection.MemberInfo>? a, IReadOnlyList<System.Reflection.MemberInfo>? b)
        {
            if (a is null || b is null)
            {
                return a is null && b is null;
            }

            return a.SequenceEqual(b);
        }

        private bool CompareBindings(IReadOnlyList<MemberBinding> a, IReadOnlyList<MemberBinding> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }

            for (var i = 0; i < a.Count; i++)
            {
                if (a[i].BindingType != b[i].BindingType || a[i].Member != b[i].Member)
                {
                    return false;
                }

                var equal = (a[i], b[i]) switch
                {
                    (MemberAssignment x, MemberAssignment y) => Compare(x.Expression, y.Expression),
                    (MemberMemberBinding x, MemberMemberBinding y) => CompareBindings(x.Bindings, y.Bindings),
                    (MemberListBinding x, MemberListBinding y) => CompareInitializers(x.Initializers, y.Initializers),
                    _ => false,
                };
                if (!equal)
                {
                    return false;
                }
            }

            return true;
        }

        private bool CompareInitializers(IReadOnlyList<ElementInit> a, IReadOnlyList<ElementInit> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }

            for (var i = 0; i < a.Count; i++)
            {
                if (a[i].AddMethod != b[i].AddMethod || !CompareList(a[i].Arguments, b[i].Arguments))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
