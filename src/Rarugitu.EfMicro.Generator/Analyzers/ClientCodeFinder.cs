using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Rarugitu.EfMicro.Generator.Analyzers
{
    /// <summary>
    /// Finds the code in a query's results that depends on a row and has no SQL translation (EFM1012). It follows the query
    /// from its last operator to its first, like the translator reads a projection: only the parts of a <c>Select</c> that
    /// later operators read count, and what does not depend on a row is evaluated once, before the query, and sent as a
    /// parameter.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What is read of the whole query's results follows from its uses. A use that could read any part of them, such as a
    /// method that takes the query, counts as reading nothing: the run-time check finds what it needs.
    /// </para>
    /// <para>
    /// Only results can be computed on the client: a condition or sort key without a translation is a translation error in
    /// any case, so those lambdas are left to the run-time error.
    /// </para>
    /// </remarks>
    internal sealed class ClientCodeFinder
    {
        private readonly QueryOperations _queries;
        private readonly Action<IOperation> _report;
        private readonly HashSet<ISymbol> _rows = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ISymbol, Usage> _usages = new(SymbolEqualityComparer.Default);
        private readonly HashSet<SyntaxNode> _reported = new();
        private HashSet<ITypeSymbol>? _created;

        public ClientCodeFinder(QueryOperations queries, Action<IOperation> report)
        {
            _queries = queries;
            _report = report;
        }

        [Flags]
        private enum Found
        {
            Nothing = 0,

            /// <summary>The value depends on a row, or is a query.</summary>
            Row = 1,

            /// <summary>Client code was reported inside.</summary>
            ClientCode = 2,
        }

        /// <summary>Reports the client code of a whole query, given its last operator.</summary>
        public void VisitQuery(IInvocationOperation last)
        {
            var usage = ResultUsage(last, new HashSet<ISymbol>(SymbolEqualityComparer.Default));
            _created = _queries.CreatedTypes(last);
            VisitOperators(Operators(last, out _), usage, last: null);
        }

        /// <summary>
        /// What surely is read of a query's results: everything where the query runs or is returned, or what the queries built
        /// from it or from its variable read.
        /// </summary>
        private Usage ResultUsage(IOperation query, HashSet<ISymbol> variables)
        {
            if (_queries.QueryFrom(query) is { } last)
            {
                return new ClientCodeFinder(_queries, _ => { }).VisitOperators(Operators(last, out _), ResultUsage(last, variables), last: null);
            }

            var usage = new Usage();
            if (_queries.IsInsideQuery(query))
            {
                return usage;
            }

            if (query is IInvocationOperation && !QueryAnalyzer.IsQueryable(query.Type))
            {
                // The operator runs the query.
                return Usage.All;
            }

            if (QueryOperations.AssignedVariable(query) is { } variable)
            {
                if (variables.Add(variable))
                {
                    foreach (var use in QueryOperations.Uses(variable, query))
                    {
                        usage.Add(ResultUsage(use, variables));
                    }
                }

                return usage;
            }

            return QueryOperations.User(query) switch
            {
                IReturnOperation or IForEachLoopOperation or ISpreadOperation => Usage.All,

                // A sequence can only be enumerated, but an operator of another query may not read every member.
                IArgumentOperation { Parameter: { } parameter, Parent: var call } when Translations.IsSequence(parameter.Type) && !QueryAnalyzer.IsQueryable(parameter.Type)
                    => call is IInvocationOperation @operator && _queries.IsQueryOperator(@operator) ? usage : Usage.All,
                _ => usage,
            };
        }

        /// <summary>The operators of a query from the last to the first, and what the first one is applied to.</summary>
        private List<IInvocationOperation> Operators(IInvocationOperation last, out IOperation? source)
        {
            var operators = new List<IInvocationOperation>();
            source = last;
            while (source is IInvocationOperation call && _queries.IsLinqOperator(call))
            {
                operators.Add(call);
                source = QueryOperations.Source(call);
            }

            return operators;
        }

        /// <summary>
        /// Visits the projections of <paramref name="operators"/> when <paramref name="usage"/> of their result is read, and
        /// returns what is read of the elements they start from. The lambda of <paramref name="last"/>, if given, can run on
        /// the client too.
        /// </summary>
        private Usage VisitOperators(List<IInvocationOperation> operators, Usage usage, IInvocationOperation? last)
        {
            foreach (var parameter in operators.SelectMany(o => o.Arguments).Select(a => Lambda(a.Value)).OfType<IAnonymousFunctionOperation>().SelectMany(l => l.Symbol.Parameters))
            {
                _rows.Add(parameter);
            }

            foreach (var call in operators)
            {
                usage = VisitOperator(call, usage, isClientCode: call == last);
            }

            return usage;
        }

        private Usage VisitOperator(IInvocationOperation call, Usage usage, bool isClientCode)
        {
            var lambdas = call.Arguments.Where(a => a.Parameter?.Ordinal > 0).OrderBy(a => a.Parameter!.Ordinal).Select(a => Lambda(a.Value)).OfType<IAnonymousFunctionOperation>().ToList();
            var name = call.TargetMethod.Name;
            if (name.EndsWith("Async", StringComparison.Ordinal))
            {
                name = name.Substring(0, name.Length - 5);
            }

            switch (name)
            {
                case "Select" when lambdas.Count == 1:
                    Visit(Body(lambdas[0]), usage);
                    return UsageOf(lambdas[0], 0);

                case "SelectMany" when lambdas.Count == 1:
                    VisitRows(Body(lambdas[0]), usage);
                    return UsageOf(lambdas[0], 0);

                case "SelectMany" when lambdas.Count == 2:
                {
                    Visit(Body(lambdas[1]), usage);
                    VisitRows(Body(lambdas[0]), UsageOf(lambdas[1], 1));
                    return UsageOf(lambdas[0], 0).With(UsageOf(lambdas[1], 0));
                }

                case "Join" or "LeftJoin" or "RightJoin" or "GroupJoin" when lambdas.Count == 3:
                    Visit(Body(lambdas[2]), usage);
                    Visit(call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 1)?.Value, UsageOf(lambdas[2], 1));
                    return UsageOf(lambdas[2], 0);

                case "GroupBy":
                    // Groups are read through aggregates, which run only in SQL: nothing before the GroupBy can be client code.
                    if (lambdas.LastOrDefault() is { Symbol.Parameters.Length: 2 } result)
                    {
                        Visit(Body(result), usage);
                    }

                    return Usage.None;

                case "Any" or "All" or "Count" or "LongCount":
                case "Sum" or "Min" or "Max" or "Average":
                    if (!isClientCode)
                    {
                        return Usage.None;
                    }

                    if (lambdas.Count == 0)
                    {
                        return name is "Any" or "Count" or "LongCount" ? Usage.None : Usage.All;
                    }

                    Visit(Body(lambdas[0]), Usage.All);
                    return UsageOf(lambdas[0], 0);

                case "Contains" or "Aggregate" or "SequenceEqual" or "MinBy" or "MaxBy" when isClientCode:
                    VisitAll(lambdas);
                    return Usage.All;

                case "First" or "FirstOrDefault" or "Single" or "SingleOrDefault" or "Last" or "LastOrDefault" when isClientCode && lambdas.Count == 1:
                    Visit(Body(lambdas[0]), Usage.All);
                    return usage.With(UsageOf(lambdas[0], 0));

                case "First" or "FirstOrDefault" or "Single" or "SingleOrDefault" or "Last" or "LastOrDefault" or "ElementAt" or "ElementAtOrDefault":
                case "Where" or "OrderBy" or "OrderByDescending" or "ThenBy" or "ThenByDescending" or "Order" or "OrderDescending" or "Reverse" or "Skip" or "Take":
                case "Cast" or "OfType" or "DefaultIfEmpty" or "AsQueryable" or "AsEnumerable" or "AsAsyncEnumerable":
                case "ToList" or "ToArray" or "ToHashSet" or "ToDictionary" or "ForEach" or "ToQueryString":
                case "Include" or "ThenInclude" or "AsSplitQuery" or "AsSingleQuery" or "AsNoTracking" or "IgnoreQueryFilters" or "TagWith":
                    return usage;

                default:
                    // Distinct and set operations need SQL values; other operators are not supported.
                    return Usage.None;
            }
        }

        /// <summary>Reports the client code in <paramref name="operation"/> when <paramref name="usage"/> of its value is read.</summary>
        private Found Visit(IOperation? operation, Usage usage)
        {
            switch (operation)
            {
                case null or { ConstantValue.HasValue: true }:
                    return Found.Nothing;

                case var _ when usage.IsNone:
                    return DependsOnRow(operation) ? Found.Row : Found.Nothing;

                // SQL has no conversion a type declares itself.
                case IConversionOperation { OperatorMethod: { } conversion } when !SymbolHelpers.IsInSystemNamespace(conversion.ContainingType):
                    return ReportUnless(false, operation, VisitAll(operation.ChildOperations));

                case IConversionOperation or ITranslatedQueryOperation:
                    return Visit(operation.ChildOperations.FirstOrDefault(), usage);

                case IBinaryOperation binary when NullTested(binary) is { } tested:
                    return Visit(tested, Usage.IsNull);

                case IBinaryOperation binary:
                    return ReportUnless(Translations.MayTranslate(binary), binary, VisitAll(binary.ChildOperations));

                case IParameterReferenceOperation { Parameter: var parameter } when _rows.Contains(parameter):
                    if (!_usages.TryGetValue(parameter, out var read))
                    {
                        _usages.Add(parameter, read = new Usage());
                    }

                    read.Add(usage);
                    return Found.Row;

                case IAnonymousObjectCreationOperation anonymous:
                    return VisitInitializers(anonymous.Initializers, usage);

                case IObjectCreationOperation creation:
                {
                    var found = Found.Nothing;
                    foreach (var argument in creation.Arguments)
                    {
                        found |= Visit(argument.Value, argument.Parameter is { } parameter ? usage.Member(parameter.Name) : usage);
                    }

                    return creation.Initializer is { } initializer ? found | VisitInitializers(initializer.Initializers, usage) : found;
                }

                case IArrayCreationOperation { Initializer: { } elements }:
                    return VisitAll(elements.ElementValues);

                // The compiler does not remove the other branch from an expression tree, but the translator does.
                case IConditionalOperation { Condition.ConstantValue: { HasValue: true, Value: bool condition } } conditional:
                    return Visit(condition ? conditional.WhenTrue : conditional.WhenFalse, usage);

                case IConditionalOperation conditional:
                    return Visit(conditional.Condition, Usage.All) | Visit(conditional.WhenTrue, usage) | Visit(conditional.WhenFalse, usage);

                case ICoalesceOperation coalesce:
                    return Visit(coalesce.Value, usage) | Visit(coalesce.WhenNull, usage);

                case IPropertyReferenceOperation { Instance: { } instance } property:
                    return VisitProperty(property, instance, usage);

                case IFieldReferenceOperation { Instance: { } instance } field:
                    return Visit(instance, Usage.Of(field.Field.Name, usage));

                case IInvocationOperation call when _queries.IsLinqOperator(call):
                    return VisitSequence(call, usage);

                // A method that returns a query runs before this query, which then contains the returned one.
                case IInvocationOperation call when QueryAnalyzer.IsQueryable(call.Type) && !ReadsRow(call):
                    return Found.Row;

                case IInvocationOperation call:
                {
                    var found = Visit(call.Instance, Usage.All);
                    foreach (var argument in call.Arguments)
                    {
                        found |= VisitArgument(argument.Value);
                    }

                    return IsDatabaseFunction(call.TargetMethod) ? found | Found.Row : ReportUnless(Translations.MayTranslate(call.TargetMethod, QueryOperations.Unwrap(call.Instance)?.Type), call, found);
                }

                // An interpolated string is string.Format in an expression tree.
                case IInterpolatedStringOperation or IArrayElementReferenceOperation:
                    return ReportUnless(false, operation, VisitAll(operation.ChildOperations));

                case IAnonymousFunctionOperation lambda:
                    return Visit(Body(lambda), Usage.All);

                default:
                    return VisitAll(operation.ChildOperations) | (QueryAnalyzer.IsQueryable(operation.Type) ? Found.Row : Found.Nothing);
            }
        }

        /// <summary>An argument of a method that is not a LINQ operator.</summary>
        private Found VisitArgument(IOperation argument)
        {
            if (QueryOperations.Unwrap(argument) is not { } value || !QueryAnalyzer.IsQueryable(value.Type))
            {
                return Visit(argument, Usage.All);
            }

            // A query is passed as it is, before this query runs. One that reads the row cannot be: the run time rejects it
            // in any case.
            return !ReadsRow(value) ? Found.Nothing
                : IsMethodOfRow(value) ? Visit(value, Usage.All)
                : Found.Row | Found.ClientCode;
        }

        private Found VisitAll(IEnumerable<IOperation> operations)
        {
            var found = Found.Nothing;
            foreach (var operation in operations)
            {
                found |= Visit(operation, Usage.All);
            }

            return found;
        }

        private Found VisitInitializers(IEnumerable<IOperation> initializers, Usage usage)
        {
            var found = Found.Nothing;
            foreach (var initializer in initializers)
            {
                found |= initializer switch
                {
                    ISimpleAssignmentOperation { Target: IPropertyReferenceOperation target } assignment => Visit(assignment.Value, usage.Member(target.Property.Name)),
                    ISimpleAssignmentOperation { Target: IFieldReferenceOperation target } assignment => Visit(assignment.Value, usage.Member(target.Field.Name)),

                    // { X = { A = 1 } } and the elements of a collection initializer, which are calls of Add.
                    IMemberInitializerOperation member => VisitInitializers(member.Initializer.Initializers, Usage.All),
                    IInvocationOperation add => VisitAll(add.Arguments.Select(a => a.Value)),
                    _ => Visit(initializer, Usage.All),
                };
            }

            return found;
        }

        private Found VisitProperty(IPropertyReferenceOperation property, IOperation instance, Usage usage)
        {
            var symbol = property.Property;
            if (symbol.IsIndexer)
            {
                var found = Visit(instance, Usage.All) | VisitAll(property.Arguments.Select(a => a.Value));
                return ReportUnless(Translations.MayTranslate(symbol, symbol.ContainingType), property, found);
            }

            var receiver = QueryOperations.Unwrap(instance)?.Type ?? symbol.ContainingType;
            if (symbol.Name is "Count" or "Length" && Translations.IsSequence(receiver) && !Translations.IsByteArray(receiver))
            {
                // The number of elements is a COUNT, whatever the elements are.
                return QueryOperations.Unwrap(instance) is IInvocationOperation call && _queries.IsLinqOperator(call)
                    ? VisitSequence(call, Usage.None)
                    : VisitSource(instance, Usage.None);
            }

            // A settable property with [NotMapped] has a value where the query creates the object.
            var isTranslated = Translations.MayTranslate(symbol, receiver)
                               && (!Translations.IsUnmapped(symbol, receiver) || (symbol.SetMethod is not null && _created?.Contains(receiver) != false));
            return ReportUnless(isTranslated, property, Visit(instance, Usage.Of(symbol.Name, usage)));
        }

        /// <summary>The object that is compared with <see langword="null"/>, or <see langword="null"/>. A scalar value has to be computed for that.</summary>
        private static IOperation? NullTested(IBinaryOperation binary)
        {
            var tested = IsNull(binary.RightOperand) ? binary.LeftOperand : IsNull(binary.LeftOperand) ? binary.RightOperand : null;
            return binary.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals && binary.OperatorMethod is null
                   && QueryOperations.Unwrap(tested) is { Type: { } type } && !Translations.IsScalar(type) && !Translations.IsByteArray(type)
                ? tested
                : null;

            static bool IsNull(IOperation operand) => QueryOperations.Unwrap(operand) is { ConstantValue: { HasValue: true, Value: null } };
        }

        /// <summary>LINQ inside a projection: over rows (a navigation, another set, a group) or over a local collection.</summary>
        private Found VisitSequence(IInvocationOperation last, Usage usage)
        {
            var operators = Operators(last, out var source);
            if (source is null)
            {
                return Found.Nothing;
            }

            if (DependsOnRow(source))
            {
                // A subquery, or a collection that is loaded for client code in the last operator. Groups are never loaded.
                var isClientCode = ReturnsValue(last) && source.Type is not INamedTypeSymbol { Name: "IGrouping" };
                var isValue = Translations.IsScalar(source.Type) || Translations.IsByteArray(source.Type);
                if ((isValue || IsMethodOfRow(source)) && (!isClientCode || operators.Any(o => o.TargetMethod.Name is "ToList" or "ToArray" or "ToHashSet" or "AsEnumerable")))
                {
                    // Neither the characters of a text nor the result of a method are rows: the run time rejects a collection
                    // made from them in any case.
                    return Found.Row | Found.ClientCode;
                }

                if (isValue)
                {
                    return ReportUnless(false, operators[operators.Count - 1], Visit(source, Usage.All));
                }

                // Without a row, these run once, before the query.
                var isTranslated = last.TargetMethod.Name is not ("Aggregate" or "SequenceEqual" or "MinBy" or "MaxBy") || !ReadsRow(last);
                var reported = _reported.Count;
                var read = VisitOperators(operators, usage, isClientCode ? last : null);
                var found = VisitSource(source, read) | Found.Row;
                if (last.TargetMethod.Name == "Contains")
                {
                    found |= VisitAll(last.Arguments.Where(a => a.Parameter?.Ordinal == 1).Select(a => a.Value));
                }

                return ReportUnless(isTranslated, last, _reported.Count > reported ? found | Found.ClientCode : found);
            }

            // Evaluated before the query, unless an operator reads the row.
            operators.Reverse();
            foreach (var call in operators)
            {
                var found = VisitAll(call.Arguments.Where(a => a.Parameter?.Ordinal > 0).Select(a => a.Value));
                if (found != Found.Nothing)
                {
                    return ReportUnless(IsMembershipTest(call), call, found);
                }
            }

            return Found.Nothing;
        }

        /// <summary>Visits the collection of a SelectMany. The result of a method is not rows: the run time rejects it in any case.</summary>
        private void VisitRows(IOperation? collection, Usage elements)
        {
            if (collection is not null && !IsMethodOfRow(collection))
            {
                Visit(collection, elements);
            }
        }

        /// <summary>Visits what a sequence is made from, when <paramref name="elements"/> of its elements are read.</summary>
        private Found VisitSource(IOperation source, Usage elements)
            => Visit(source, IsMethodOfRow(source) ? Usage.All : elements);

        /// <summary>A method other than a LINQ operator that is called for each row. Its result is needed even when only its length is read.</summary>
        private bool IsMethodOfRow(IOperation source)
            => QueryOperations.Unwrap(source) is IInvocationOperation call && !_queries.IsLinqOperator(call) && ReadsRow(call);

        /// <summary>Whether the operator returns one value, so that the collection it reads can be loaded for it.</summary>
        private static bool ReturnsValue(IInvocationOperation call)
            => call.TargetMethod.Name is "Any" or "All" or "Count" or "LongCount" or "Sum" or "Min" or "Max" or "Average"
                   or "Contains" or "Aggregate" or "SequenceEqual" or "MinBy" or "MaxBy"
               || (call.TargetMethod.Name is "First" or "FirstOrDefault" or "Single" or "SingleOrDefault" or "Last" or "LastOrDefault" or "ElementAt" or "ElementAtOrDefault"
                   && Translations.IsScalar(call.Type));

        /// <summary><c>list.Contains(x)</c>, and <c>list.Any(i =&gt; i == x)</c> or <c>list.All(i =&gt; i != x)</c>, which mean the same.</summary>
        private static bool IsMembershipTest(IInvocationOperation call)
        {
            if (call.TargetMethod.Name == "Contains")
            {
                return true;
            }

            if (call.TargetMethod.Name is not ("Any" or "All")
                || call.Arguments.Select(a => Lambda(a.Value)).OfType<IAnonymousFunctionOperation>().FirstOrDefault() is not { Symbol.Parameters.Length: 1 } lambda)
            {
                return false;
            }

            var element = lambda.Symbol.Parameters[0];
            var condition = QueryOperations.Unwrap(Body(lambda));
            if (condition is IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } not)
            {
                condition = QueryOperations.Unwrap(not.Operand);
            }

            return condition switch
            {
                IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } binary => IsElement(binary.LeftOperand) || IsElement(binary.RightOperand),
                IInvocationOperation { TargetMethod.Name: "Equals" } equals => IsElement(equals.Instance) || equals.Arguments.Any(a => IsElement(a.Value)),
                _ => false,
            };

            bool IsElement(IOperation? operand)
                => QueryOperations.Unwrap(operand) is IParameterReferenceOperation reference && SymbolEqualityComparer.Default.Equals(reference.Parameter, element);
        }

        /// <summary>Whether the value must be computed per row, so it cannot be evaluated once before the query.</summary>
        private bool DependsOnRow(IOperation operation)
            => operation.DescendantsAndSelf().Any(o => o switch
            {
                IParameterReferenceOperation parameter => _rows.Contains(parameter.Parameter) || QueryAnalyzer.IsQueryable(parameter.Type),
                IInvocationOperation call => IsDatabaseFunction(call.TargetMethod) || QueryAnalyzer.IsQueryable(call.Type),
                IPropertyReferenceOperation or IFieldReferenceOperation or ILocalReferenceOperation => QueryAnalyzer.IsQueryable(o.Type),
                _ => false,
            });

        /// <summary>Whether the value is computed from a row. A query alone (<c>db.Orders</c>) is not.</summary>
        private bool ReadsRow(IOperation operation)
            => operation.DescendantsAndSelf().Any(o => o is IParameterReferenceOperation parameter && _rows.Contains(parameter.Parameter));

        /// <summary>Functions the database evaluates per row, whatever their arguments are.</summary>
        private static bool IsDatabaseFunction(IMethodSymbol method)
            => SymbolHelpers.IsCoreType(method.ContainingType, "MicroFunctions")
               || (method.Name == "NewGuid" && method.ContainingType is { Name: "Guid", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } });

        /// <summary>
        /// Reports <paramref name="code"/> when it depends on a row and has no translation. Of nested code without a
        /// translation, only the innermost is reported, as at run time.
        /// </summary>
        private Found ReportUnless(bool isTranslated, IOperation code, Found found)
        {
            if (isTranslated || found != Found.Row)
            {
                return found;
            }

            if (_reported.Add(code.Syntax))
            {
                _report(code);
            }

            return found | Found.ClientCode;
        }

        private Usage UsageOf(IAnonymousFunctionOperation lambda, int parameter)
            => lambda.Symbol.Parameters.Length > parameter && _usages.TryGetValue(lambda.Symbol.Parameters[parameter], out var usage) ? usage : Usage.None;

        private static IAnonymousFunctionOperation? Lambda(IOperation? argument)
        {
            while (true)
            {
                switch (argument)
                {
                    case IConversionOperation conversion:
                        argument = conversion.Operand;
                        break;
                    case IDelegateCreationOperation creation:
                        argument = creation.Target;
                        break;
                    default:
                        return argument as IAnonymousFunctionOperation;
                }
            }
        }

        private static IOperation? Body(IAnonymousFunctionOperation lambda)
            => lambda.Body.Operations.FirstOrDefault() is IReturnOperation { ReturnedValue: { } value } ? value : null;

        /// <summary>The parts of a value that are read: all of it, some of its members, or nothing. For a sequence, of its elements.</summary>
        private sealed class Usage
        {
            public static readonly Usage None = new();
            public static readonly Usage All = new() { _isAll = true };

            /// <summary>Only whether the value is <see langword="null"/>.</summary>
            public static readonly Usage IsNull = new() { _isNullTest = true };

            private bool _isAll;
            private bool _isNullTest;
            private Dictionary<string, Usage>? _members;

            public bool IsNone => !_isAll && !_isNullTest && _members is null;

            /// <summary>A value of which the member <paramref name="name"/> is read.</summary>
            public static Usage Of(string name, Usage usage)
            {
                var result = new Usage();
                result.Add(name, usage);
                return result;
            }

            /// <summary>What is read of a member. Constructor parameters set the member of their name in any case, as in the translator.</summary>
            public Usage Member(string name) => _isAll ? All : _members is not null && _members.TryGetValue(name, out var usage) ? usage : None;

            public void Add(Usage other)
            {
                _isAll |= other._isAll;
                _isNullTest |= other._isNullTest;
                if (other._members is not null)
                {
                    foreach (var member in other._members)
                    {
                        Add(member.Key, member.Value);
                    }
                }
            }

            public Usage With(Usage other)
            {
                var result = new Usage();
                result.Add(this);
                result.Add(other);
                return result;
            }

            private void Add(string name, Usage usage)
            {
                _members ??= new Dictionary<string, Usage>(StringComparer.OrdinalIgnoreCase);
                if (!_members.TryGetValue(name, out var member))
                {
                    _members.Add(name, member = new Usage());
                }

                member.Add(usage);
            }
        }
    }
}
