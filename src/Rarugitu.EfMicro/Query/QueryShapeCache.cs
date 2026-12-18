using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Query.Execution;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// The front of the plan cache (QRY-10): maps the shape of a query expression <em>as the user built it</em> to its plan
/// and parameter layout, so a warm execution neither rebuilds the expression tree (<see cref="ParameterExtractor"/>)
/// nor hashes and compares the parameterized tree.
/// <para>
/// One read-only pass over the expression (<see cref="Analyzer"/>) finds the subtrees the extractor would turn into
/// parameters ("slots", in extraction order) and hashes the rest: literal constants by value (with the rules of
/// <see cref="ConstantValueEquality"/>), slots by structure and
/// types only. A hit compares the expression with the cached one under the same rules and evaluates the slots with
/// <see cref="ParameterExtractor.EvaluateValue"/>, so values are computed exactly as before. On a miss the regular
/// extractor runs; its parameters must come from the same nodes as the analysis's slots, otherwise the shape is not
/// cached and always takes the regular path. Cached expressions keep no captured values: constants inside slots are
/// replaced before an expression is stored, and query roots are stored without their context instance.
/// </para>
/// <para>
/// Bounded (A-2): past <see cref="Capacity"/> shapes the least recently used ones are evicted (<see cref="ClockRing{T}"/>),
/// a warning is logged once and misses are counted. Lookups take no lock.
/// </para>
/// </summary>
internal sealed class QueryShapeCache : IObservedQueryCache
{
    [ThreadStatic]
    private static Analyzer? t_analyzer;

    [ThreadStatic]
    private static (LambdaExpression[] A, LambdaExpression[] B)? t_scopes;

    // Created with the first shape: a pipeline uses the cache once a query runs again (cold start, PRD §9).
    private ConcurrentDictionary<int, Entry[]>? _entries;
    private readonly ClockRing<Entry> _ring = new();
    private readonly Lock _sync = new();
    private readonly QueryCacheInfo _info;
    private int _count;

    public QueryShapeCache(QueryCacheInfo? info = null, int capacity = PlanCache<QueryPlan>.MaxEntries)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _info = info ?? QueryCacheInfo.Unnamed("query_shape");
        Capacity = capacity;
    }

    /// <summary>The maximum number of cached shapes.</summary>
    public int Capacity { get; }

    string IObservedQueryCache.Kind => _info.Kind;

    string IObservedQueryCache.ContextName => _info.ContextName;

    string IObservedQueryCache.DbSystemName => _info.DbSystemName;

    /// <summary>A cached shape: the stored (sanitized) expression, its slots, the parameter names and the plan.</summary>
    internal sealed class Entry(int hash, Expression root, Expression[] slots, SlotKind[] kinds, Expression?[] inlined, string[] names, int valueCount, QueryPlan plan)
        : CacheEntry
    {
        /// <summary>The bucket of the entry (the analysis hash).</summary>
        public int Hash { get; } = hash;

        public Expression Root { get; } = root;

        public Expression[] Slots { get; } = slots;

        public SlotKind[] Kinds { get; } = kinds;

        /// <summary>For <see cref="SlotKind.InlinedRoot"/> slots, the query root the captured set must have.</summary>
        public Expression?[] Inlined { get; } = inlined;

        /// <summary>The extracted parameter names, then the names of the plan's runtime parameters.</summary>
        public string[] Names { get; } = names;

        public int ValueCount { get; } = valueCount;

        public QueryPlan Plan { get; } = plan;
    }

    internal enum SlotKind : byte
    {
        /// <summary>The value becomes the next parameter.</summary>
        Value,

        /// <summary>A captured <c>MicroSet&lt;T&gt;</c> (or other root-only query), inlined into the expression.</summary>
        InlinedRoot,
    }

    /// <summary>The number of cached shapes (used by tests).</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>
    /// Analyzes <paramref name="query"/> for <paramref name="context"/>; returns <see langword="null"/> when its shape
    /// cannot use the cache, which includes a query root of another context instance (the extractor rejects it, A-5).
    /// </summary>
    public static Analysis? Analyze(Expression query, MicroContext context)
    {
        var analyzer = t_analyzer ?? new Analyzer();
        t_analyzer = null; // rented: evaluating slots may run another query on this thread
        var info = analyzer.Run(query, context);
        if (analyzer.Unsupported)
        {
            analyzer.Reset();
            t_analyzer = analyzer;
            return null;
        }

        return new Analysis(analyzer, info.Effective);
    }

    /// <summary>The slots and hash of one expression; return it with <see cref="Release"/>.</summary>
    internal readonly struct Analysis(Analyzer analyzer, int hash)
    {
        public int Hash { get; } = hash;

        public List<Expression> Slots => analyzer.Slots;

        public void Release()
        {
            analyzer.Reset();
            t_analyzer = analyzer;
        }
    }

    public Entry? Find(Expression query, in Analysis analysis)
    {
        if (Volatile.Read(ref _entries) is not { } entries || !entries.TryGetValue(analysis.Hash, out var bucket))
        {
            return null;
        }

        foreach (var entry in bucket)
        {
            if (entry.Slots.Length != analysis.Slots.Count)
            {
                continue;
            }

            var comparer = new Comparer(entry.Slots, analysis.Slots);
            var equal = comparer.Compare(entry.Root, query);
            comparer.Release();
            if (equal)
            {
                entry.Touch();
                return entry;
            }
        }

        return null;
    }

    /// <summary>Counts a lookup that found no usable shape (the regular extraction runs).</summary>
    public void RecordMiss() => Diagnostics.MicroTelemetry.RecordCacheMiss(this);

    /// <summary>
    /// Caches the shape of <paramref name="query"/> after a regular extraction, when the extractor took its values from
    /// exactly the analysis's slots (<paramref name="sources"/>, in order).
    /// </summary>
    public void TryAdd(Expression query, in Analysis analysis, List<(Expression Node, Expression? Inlined)> sources, IEnumerable<string> names, int valueCount, QueryPlan plan, Diagnostics.MicroLogger? logger = null)
    {
        var slots = analysis.Slots;
        if (sources.Count != slots.Count)
        {
            return;
        }

        for (var i = 0; i < slots.Count; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (ReferenceEquals(slots[i], slots[j]))
                {
                    // A node shared by two places can't be told apart when comparing.
                    return;
                }
            }
        }

        var kinds = new SlotKind[slots.Count];
        var inlined = new Expression?[slots.Count];
        var values = 0;
        for (var i = 0; i < slots.Count; i++)
        {
            var (node, inlinedExpression) = sources[i];
            if (!ReferenceEquals(node, slots[i]))
            {
                return;
            }

            if (inlinedExpression is null)
            {
                values++;
            }
            else if (inlinedExpression is EntityQueryRootExpression inlinedRoot)
            {
                kinds[i] = SlotKind.InlinedRoot;
                inlined[i] = inlinedRoot.Unbound; // the cache keeps no context instance
            }
            else
            {
                return;
            }
        }

        if (values != valueCount)
        {
            return;
        }

        var allNames = new string[valueCount + plan.RuntimeParameters.Length];
        var n = 0;
        foreach (var name in names)
        {
            allNames[n++] = name;
        }

        foreach (var runtime in plan.RuntimeParameters)
        {
            allNames[n++] = runtime.Name;
        }

        var sanitizer = new Sanitizer(slots);
        var root = sanitizer.Visit(query)!;
        if (sanitizer.Stored.Any(s => s is null))
        {
            return;
        }

        var entry = new Entry(analysis.Hash, root, sanitizer.Stored!, kinds, inlined, allNames, valueCount, plan);
        Entry? evicted;
        lock (_sync)
        {
            var entries = _entries;
            if (entries is null)
            {
                Volatile.Write(ref _entries, entries = new());
            }

            if (entries.TryGetValue(entry.Hash, out var bucket) && bucket.Length >= 8)
            {
                return;
            }

            evicted = _ring.Add(entry, Capacity);
            if (evicted is not null)
            {
                Remove(entries, evicted);
            }

            entries[entry.Hash] = entries.TryGetValue(entry.Hash, out bucket) ? [.. bucket, entry] : [entry];
            Volatile.Write(ref _count, _ring.Count);
        }

        if (evicted is not null)
        {
            _info.WarnFull(logger, Capacity);
        }
    }

    /// <summary>Removes an evicted entry from its bucket (under the lock; lookups see the old or the new bucket).</summary>
    private static void Remove(ConcurrentDictionary<int, Entry[]> entries, Entry entry)
    {
        if (!entries.TryGetValue(entry.Hash, out var bucket))
        {
            return;
        }

        var index = Array.IndexOf(bucket, entry);
        if (index < 0)
        {
            return;
        }

        if (bucket.Length == 1)
        {
            entries.TryRemove(entry.Hash, out _);
        }
        else
        {
            entries[entry.Hash] = [.. bucket.AsSpan(0, index), .. bucket.AsSpan(index + 1)];
        }
    }

    // ------------------------------------------------------------------ analysis

    /// <summary>Hash and slot information of a subtree.</summary>
    internal struct NodeInfo
    {
        /// <summary>The smallest lambda depth of a referenced parameter (<see cref="int.MaxValue"/>: none).</summary>
        public int MinRef;

        public bool Blocked;

        /// <summary>The hash as seen by the enclosing node: slots by structure, everything else with constant values.</summary>
        public int Effective;

        /// <summary>The hash by structure and types only (used when an ancestor is evaluated as a whole).</summary>
        public int Structural;
    }

    /// <summary>
    /// Mirrors <see cref="ParameterExtractor.Nominator"/> (what is evaluatable) and <see cref="ParameterExtractor"/>
    /// (which evaluatable subtrees become parameters) in one bottom-up pass without allocations.
    /// </summary>
    internal sealed class Analyzer
    {
        private const int SlotMark = 0x5A17;
        private LambdaExpression[] _lambdas = new LambdaExpression[8];
        private int _depth;
        private MicroContext? _context;

        public List<Expression> Slots { get; } = [];

        public bool Unsupported { get; private set; }

        public void Reset()
        {
            Slots.Clear();
            Array.Clear(_lambdas);
            _depth = 0;
            _context = null;
            Unsupported = false;
        }

        public NodeInfo Run(Expression node, MicroContext context)
        {
            _context = context;
            return Visit(node);
        }

        private static int Combine(int hash, int value) => unchecked((hash * 397) ^ value);

        private static int Hash(object? value) => value is null ? 0 : value.GetHashCode();

        private NodeInfo Visit(Expression? node)
        {
            var info = new NodeInfo { MinRef = int.MaxValue };
            if (node is null || Unsupported)
            {
                return info;
            }

            var start = Slots.Count;
            var header = Combine((int)node.NodeType, node.Type.GetHashCode());
            info.Effective = header;
            info.Structural = header;
            switch (node)
            {
                case BinaryExpression binary:
                    Add(ref info, Hash(binary.Method));
                    Add(ref info, binary.IsLiftedToNull ? 1 : 0);
                    Child(ref info, binary.Left);
                    Child(ref info, binary.Conversion);
                    Child(ref info, binary.Right);
                    break;
                case UnaryExpression unary:
                    Add(ref info, Hash(unary.Method));
                    Child(ref info, unary.Operand);
                    break;
                case ConstantExpression constant:
                    info.Effective = Combine(info.Effective, constant.Value is null or System.Collections.IEnumerable and not string ? 0 : ConstantValueEquality.Hash(constant.Value));
                    break;
                case ParameterExpression parameter:
                    info.MinRef = BindingDepth(parameter);
                    break;
                case MemberExpression member:
                    Add(ref info, Hash(member.Member));
                    Child(ref info, member.Expression);
                    break;
                case MethodCallExpression call:
                    Add(ref info, Hash(call.Method));
                    Child(ref info, call.Object);
                    if (call.Method.DeclaringType == typeof(Queryable)
                        && call.Method.Name is nameof(Queryable.Skip) or nameof(Queryable.Take)
                        && call.Arguments.Count == 2
                        && call.Arguments[1] is ConstantExpression { Type: var countType } count
                        && countType == typeof(int))
                    {
                        // ParameterExtractor.VisitMethodCall: the count becomes a parameter after the source's.
                        Child(ref info, call.Arguments[0]);
                        Slots.Add(count);
                        Add(ref info, Combine(SlotMark, Combine((int)count.NodeType, count.Type.GetHashCode())));
                    }
                    else if (ParameterExtractor.IsContainsEntity(call, out var item))
                    {
                        // ParameterExtractor.VisitMethodCall: the entity becomes a parameter after the source's.
                        Child(ref info, call.Arguments[0]);
                        Slots.Add(item);
                        Add(ref info, Combine(SlotMark, Combine((int)item.NodeType, item.Type.GetHashCode())));
                    }
                    else if (ParameterExtractor.IsTagWith(call, out var tag))
                    {
                        // ParameterExtractor.VisitMethodCall: the tag's text is a value (A-2), after the source's.
                        Child(ref info, call.Arguments[0]);
                        Slots.Add(tag);
                        Add(ref info, Combine(SlotMark, Combine((int)tag.NodeType, tag.Type.GetHashCode())));
                    }
                    else
                    {
                        Arguments(ref info, call);
                    }

                    info.Blocked |= call.Method.DeclaringType == typeof(MicroFunctions)
                                    || (call.Method.DeclaringType == typeof(Guid) && call.Method.Name == nameof(Guid.NewGuid))
                                    || ParameterExtractor.IsTerminalQueryOperator(call);
                    break;
                case LambdaExpression lambda:
                    Add(ref info, lambda.Parameters.Count);
                    if (_depth == _lambdas.Length)
                    {
                        Array.Resize(ref _lambdas, _depth * 2);
                    }

                    _lambdas[_depth++] = lambda;
                    Child(ref info, lambda.Body);
                    _lambdas[--_depth] = null!;
                    break;
                case NewExpression @new:
                    Add(ref info, Hash(@new.Constructor));
                    Arguments(ref info, @new);
                    break;
                case MemberInitExpression init:
                    // The extractor visits the constructor's arguments, never the NewExpression as a whole.
                    Add(ref info, Hash(init.NewExpression.Constructor));
                    Arguments(ref info, init.NewExpression);
                    Bindings(ref info, init.Bindings);
                    break;
                case ListInitExpression listInit:
                    Add(ref info, Hash(listInit.NewExpression.Constructor));
                    Arguments(ref info, listInit.NewExpression);

                    Initializers(ref info, listInit.Initializers);
                    break;
                case ConditionalExpression conditional:
                    Child(ref info, conditional.Test);
                    Child(ref info, conditional.IfTrue);
                    Child(ref info, conditional.IfFalse);
                    break;
                case NewArrayExpression array:
                    for (var i = 0; i < array.Expressions.Count; i++)
                    {
                        Child(ref info, array.Expressions[i]);
                    }

                    break;
                case TypeBinaryExpression typeBinary:
                    Add(ref info, typeBinary.TypeOperand.GetHashCode());
                    Child(ref info, typeBinary.Expression);
                    break;
                case InvocationExpression invocation:
                    Child(ref info, invocation.Expression);
                    Arguments(ref info, invocation);

                    break;
                case IndexExpression index:
                    Add(ref info, Hash(index.Indexer));
                    Child(ref info, index.Object);
                    Arguments(ref info, index);

                    break;
                case DefaultExpression:
                    break;
                case EntityQueryRootExpression { Context: { } owner } when !ReferenceEquals(owner, _context):
                    // Another context instance's set: the regular path rejects the query (A-5).
                    Unsupported = true;
                    return info;
                case EntityQueryRootExpression or QueryParameterExpression:
                    Add(ref info, node.GetHashCode());
                    info.Blocked = true;
                    break;
                default:
                    Unsupported = true;
                    return info;
            }

            info.Blocked |= node.NodeType == ExpressionType.Extension || node.Type.IsByRefLike;
            if (!info.Blocked && info.MinRef >= _depth && ParameterExtractor.ShouldParameterize(node))
            {
                // Evaluated as a whole by the extractor (or by an enclosing node): anything inside is not a parameter.
                Slots.RemoveRange(start, Slots.Count - start);
                if (LiteralShape(node))
                {
                    // Literal subtrees stay in the tree as constants; one holding a context would be evaluated instead,
                    // which depends on the value, not the shape.
                    Unsupported |= !ParameterExtractor.IsLiteral(node);
                    return info;
                }

                // Transparent conversions stay in the tree and their operand becomes the parameter.
                var candidate = node;
                while (candidate is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
                       && ParameterExtractor.IsTransparentConversion(convert))
                {
                    candidate = convert.Operand;
                }

                if (ReferenceEquals(candidate, node))
                {
                    Slots.Add(node);
                    info.Effective = Combine(SlotMark, info.Structural);
                }
                else if (ParameterExtractor.ShouldParameterize(candidate) && !LiteralShape(candidate))
                {
                    Slots.Add(candidate);
                    info.Effective = Combine(SlotMark, info.Structural);
                }
                else
                {
                    Unsupported = true;
                }
            }

            return info;
        }

        private void Child(ref NodeInfo info, Expression? child) => Merge(ref info, Visit(child));

        private static void Add(ref NodeInfo info, int value)
        {
            info.Effective = Combine(info.Effective, value);
            info.Structural = Combine(info.Structural, value);
        }

        private void Arguments(ref NodeInfo info, IArgumentProvider arguments)
        {
            for (var i = 0; i < arguments.ArgumentCount; i++)
            {
                Merge(ref info, Visit(arguments.GetArgument(i)));
            }
        }

        private void Bindings(ref NodeInfo info, IReadOnlyList<MemberBinding> bindings)
        {
            for (var b = 0; b < bindings.Count; b++)
            {
                var binding = bindings[b];
                var hash = Combine((int)binding.BindingType, Hash(binding.Member));
                var c = new NodeInfo { MinRef = int.MaxValue, Effective = hash, Structural = hash };
                switch (binding)
                {
                    case MemberAssignment assignment:
                        Merge(ref c, Visit(assignment.Expression));
                        break;
                    case MemberMemberBinding member:
                        Bindings(ref c, member.Bindings);
                        break;
                    case MemberListBinding list:
                        Initializers(ref c, list.Initializers);
                        break;
                }

                Merge(ref info, c);
            }
        }

        private void Initializers(ref NodeInfo info, IReadOnlyList<ElementInit> initializers)
        {
            for (var i = 0; i < initializers.Count; i++)
            {
                var initializer = initializers[i];
                var hash = Hash(initializer.AddMethod);
                var c = new NodeInfo { MinRef = int.MaxValue, Effective = hash, Structural = hash };
                Arguments(ref c, initializer);

                Merge(ref info, c);
            }
        }

        private static void Merge(ref NodeInfo parent, NodeInfo child)
        {
            parent.MinRef = Math.Min(parent.MinRef, child.MinRef);
            parent.Blocked |= child.Blocked;
            parent.Effective = Combine(parent.Effective, child.Effective);
            parent.Structural = Combine(parent.Structural, child.Structural);
        }

        /// <summary>The depth of the lambda declaring <paramref name="parameter"/>; -1 when it is not declared by an enclosing lambda.</summary>
        private int BindingDepth(ParameterExpression parameter)
        {
            for (var i = _depth - 1; i >= 0; i--)
            {
                var parameters = _lambdas[i].Parameters;
                for (var j = 0; j < parameters.Count; j++)
                {
                    if (parameters[j] == parameter)
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        /// <summary>The node kinds <see cref="ParameterExtractor.IsLiteral"/> accepts, regardless of constant values.</summary>
        private static bool LiteralShape(Expression node)
        {
            switch (node)
            {
                case ConstantExpression:
                    return true;
                case NewArrayExpression { NodeType: ExpressionType.NewArrayInit } array:
                    for (var i = 0; i < array.Expressions.Count; i++)
                    {
                        if (!LiteralShape(array.Expressions[i]))
                        {
                            return false;
                        }
                    }

                    return true;
                case NewExpression @new:
                    var arguments = (IArgumentProvider)@new;
                    for (var i = 0; i < arguments.ArgumentCount; i++)
                    {
                        if (!LiteralShape(arguments.GetArgument(i)))
                        {
                            return false;
                        }
                    }

                    return arguments.ArgumentCount > 0;
                case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } convert:
                    return LiteralShape(convert.Operand);
                default:
                    return false;
            }
        }
    }

    // ------------------------------------------------------------------ comparison

    /// <summary>
    /// Structural equality of a cached expression and a new one: like <see cref="ExpressionEqualityComparer"/>, except that
    /// slots (which must be at the same places) compare by structure and types, not by constant values.
    /// </summary>
    private struct Comparer(Expression[] storedSlots, List<Expression> slots)
    {
        private LambdaExpression[]? _scopeA;
        private LambdaExpression[]? _scopeB;
        private int _depth;
        private bool _inSlot;

        public bool Compare(Expression? a, Expression? b)
        {
            if (a is null || b is null)
            {
                return a is null && b is null;
            }

            if (!_inSlot)
            {
                var slot = IndexOf(slots, b);
                if (slot >= 0 != (IndexOf(storedSlots, a) is var stored && stored >= 0) || (slot >= 0 && slot != stored))
                {
                    return false;
                }

                if (slot >= 0)
                {
                    _inSlot = true;
                    try
                    {
                        return Compare(a, b);
                    }
                    finally
                    {
                        _inSlot = false;
                    }
                }
            }

            if (a.Type != b.Type)
            {
                return false;
            }

            if (a.NodeType != b.NodeType)
            {
                // Sanitized slot constants of value types are stored as defaults.
                return _inSlot && a is DefaultExpression && b is ConstantExpression;
            }

            return (a, b) switch
            {
                (BinaryExpression x, BinaryExpression y) => x.Method == y.Method && x.IsLiftedToNull == y.IsLiftedToNull
                                                            && Compare(x.Left, y.Left) && Compare(x.Conversion, y.Conversion) && Compare(x.Right, y.Right),
                (UnaryExpression x, UnaryExpression y) => x.Method == y.Method && Compare(x.Operand, y.Operand),
                (ConstantExpression x, ConstantExpression y) => _inSlot || CompareConstants(x.Value, y.Value),
                (ParameterExpression x, ParameterExpression y) => CompareParameters(x, y),
                (MemberExpression x, MemberExpression y) => x.Member == y.Member && Compare(x.Expression, y.Expression),
                (MethodCallExpression x, MethodCallExpression y) => x.Method == y.Method && Compare(x.Object, y.Object) && CompareArguments(x, y),
                (LambdaExpression x, LambdaExpression y) => CompareLambdas(x, y),
                (NewExpression x, NewExpression y) => CompareNew(x, y),
                (MemberInitExpression x, MemberInitExpression y) => CompareNew(x.NewExpression, y.NewExpression) && CompareBindings(x.Bindings, y.Bindings),
                (ListInitExpression x, ListInitExpression y) => CompareNew(x.NewExpression, y.NewExpression) && CompareInitializers(x.Initializers, y.Initializers),
                (ConditionalExpression x, ConditionalExpression y) => Compare(x.Test, y.Test) && Compare(x.IfTrue, y.IfTrue) && Compare(x.IfFalse, y.IfFalse),
                (NewArrayExpression x, NewArrayExpression y) => CompareList(x.Expressions, y.Expressions),
                (TypeBinaryExpression x, TypeBinaryExpression y) => x.TypeOperand == y.TypeOperand && Compare(x.Expression, y.Expression),
                (InvocationExpression x, InvocationExpression y) => Compare(x.Expression, y.Expression) && CompareArguments(x, y),
                (IndexExpression x, IndexExpression y) => x.Indexer == y.Indexer && Compare(x.Object, y.Object) && CompareArguments(x, y),
                (DefaultExpression, DefaultExpression) => true,
                (EntityQueryRootExpression or QueryParameterExpression, _) => a.Equals(b),
                _ => false,
            };
        }

        private static int IndexOf(IReadOnlyList<Expression> list, Expression node)
        {
            for (var i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], node))
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool CompareConstants(object? a, object? b)
        {
            if (a is null || b is null)
            {
                return a is null && b is null;
            }

            if (a is IEnumerable<string> x && b is IEnumerable<string> y)
            {
                return x.SequenceEqual(y);
            }

            if (a is System.Collections.IEnumerable and not string)
            {
                return ReferenceEquals(a, b);
            }

            return ConstantValueEquality.Equal(a, b);
        }

        private bool CompareNew(NewExpression a, NewExpression b)
        {
            if (a.Constructor != b.Constructor || !CompareArguments(a, b))
            {
                return false;
            }

            if (a.Members is null || b.Members is null)
            {
                return a.Members is null && b.Members is null;
            }

            return a.Members.SequenceEqual(b.Members);
        }

        private bool CompareParameters(ParameterExpression a, ParameterExpression b)
        {
            for (var i = _depth - 1; i >= 0; i--)
            {
                var index = IndexOfParameter(_scopeA![i], a);
                if (index >= 0)
                {
                    return IndexOfParameter(_scopeB![i], b) == index;
                }

                if (IndexOfParameter(_scopeB![i], b) >= 0)
                {
                    return false;
                }
            }

            return a.Name == b.Name;
        }

        private static int IndexOfParameter(LambdaExpression lambda, ParameterExpression parameter)
        {
            var parameters = lambda.Parameters;
            for (var i = 0; i < parameters.Count; i++)
            {
                if (parameters[i] == parameter)
                {
                    return i;
                }
            }

            return -1;
        }

        private bool CompareLambdas(LambdaExpression a, LambdaExpression b)
        {
            if (a.Parameters.Count != b.Parameters.Count)
            {
                return false;
            }

            for (var i = 0; i < a.Parameters.Count; i++)
            {
                if (a.Parameters[i].Type != b.Parameters[i].Type)
                {
                    return false;
                }
            }

            if (_scopeA is null)
            {
                (_scopeA, _scopeB) = t_scopes ?? (new LambdaExpression[8], new LambdaExpression[8]);
                t_scopes = null;
            }

            if (_depth == _scopeA.Length)
            {
                Array.Resize(ref _scopeA, _depth * 2);
                Array.Resize(ref _scopeB, _depth * 2);
            }

            _scopeA[_depth] = a;
            _scopeB![_depth] = b;
            _depth++;
            try
            {
                return Compare(a.Body, b.Body);
            }
            finally
            {
                _depth--;
                _scopeA[_depth] = null!;
                _scopeB[_depth] = null!;
            }
        }

        /// <summary>Returns the rented scope arrays.</summary>
        public void Release()
        {
            if (_scopeA is not null)
            {
                t_scopes = (_scopeA, _scopeB!);
            }
        }

        private bool CompareArguments(IArgumentProvider a, IArgumentProvider b)
        {
            if (a.ArgumentCount != b.ArgumentCount)
            {
                return false;
            }

            for (var i = 0; i < a.ArgumentCount; i++)
            {
                if (!Compare(a.GetArgument(i), b.GetArgument(i)))
                {
                    return false;
                }
            }

            return true;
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
                if (a[i].AddMethod != b[i].AddMethod || !CompareArguments(a[i], b[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }

    // ------------------------------------------------------------------ sanitizing

    /// <summary>Copies an expression for the cache, dropping the values captured in slots (closures, contexts).</summary>
    private sealed class Sanitizer(List<Expression> slots) : ExpressionVisitor
    {
        private bool _inSlot;

        public Expression?[] Stored { get; } = new Expression?[slots.Count];

        public override Expression? Visit(Expression? node)
        {
            if (node is null || _inSlot)
            {
                return base.Visit(node);
            }

            var index = -1;
            for (var i = 0; i < slots.Count; i++)
            {
                if (ReferenceEquals(slots[i], node))
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                return base.Visit(node);
            }

            _inSlot = true;
            try
            {
                var stored = base.Visit(node)!;
                Stored[index] = stored;
                return stored;
            }
            finally
            {
                _inSlot = false;
            }
        }

        protected override Expression VisitConstant(ConstantExpression node)
        {
            if (!_inSlot || node.Value is null)
            {
                return node;
            }

            return node.Type.IsValueType ? Expression.Default(node.Type) : Expression.Constant(null, node.Type);
        }

        protected override Expression VisitExtension(Expression node) => node is EntityQueryRootExpression root ? root.Unbound : node;
    }
}
