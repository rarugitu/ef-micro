using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Rarugitu.EfMicro.Generator
{
    /// <summary>
    /// Finds the value types that queries may project into collections (<c>c.Orders.Select(o =&gt; o.Status).ToList()</c>).
    /// NativeAOT cannot create <c>List&lt;T&gt;</c> for a value type <c>T</c> at run time unless its code was compiled ahead
    /// of time, so the generator registers each such type with a statically typed call
    /// (<c>GeneratedCodeRegistry.RegisterCollectionElement&lt;T&gt;()</c>). Common value types (primitives, <c>decimal</c>,
    /// <c>Guid</c>, the date and time types and their nullable forms) are compiled into the runtime and not registered.
    /// </summary>
    /// <remarks>
    /// Looks inside every lambda converted to an expression tree and every query expression over <c>IQueryable&lt;T&gt;</c>,
    /// and keeps the element type of every sequence-typed subexpression whose elements are an accessible value type. That
    /// finds more types than queries project (harmless: a few more registrations), and does not depend on which LINQ
    /// operators produced the sequence.
    /// </remarks>
    internal static class CollectionElementExtractor
    {
        public static bool IsCandidate(SyntaxNode node) => node is LambdaExpressionSyntax or QueryExpressionSyntax;

        public static CollectionElementsModel Extract(GeneratorSyntaxContext context, CancellationToken cancellationToken)
        {
            var model = context.SemanticModel;
            if (!IsQueryCode(context.Node, model, cancellationToken))
            {
                return CollectionElementsModel.Empty;
            }

            var compilation = model.Compilation;
            var found = new SortedSet<string>(System.StringComparer.Ordinal);
            var suppressions = new SortedSet<string>(System.StringComparer.Ordinal);
            foreach (var node in context.Node.DescendantNodesAndSelf())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (node is not ExpressionSyntax expression)
                {
                    continue;
                }

                var info = model.GetTypeInfo(expression, cancellationToken);
                Add(info.Type, compilation, found, suppressions);
                if (!SymbolEqualityComparer.Default.Equals(info.Type, info.ConvertedType))
                {
                    Add(info.ConvertedType, compilation, found, suppressions);
                }
            }

            return found.Count == 0
                ? CollectionElementsModel.Empty
                : new CollectionElementsModel(found.ToEquatableArray(), suppressions.ToEquatableArray());
        }

        /// <summary>A lambda converted to <c>Expression&lt;TDelegate&gt;</c>, or a query expression over <c>IQueryable&lt;T&gt;</c>.</summary>
        private static bool IsQueryCode(SyntaxNode node, SemanticModel model, CancellationToken cancellationToken)
        {
            if (node is LambdaExpressionSyntax)
            {
                return model.GetTypeInfo(node, cancellationToken).ConvertedType is INamedTypeSymbol { IsGenericType: true } converted
                       && converted.OriginalDefinition.MetadataName == "Expression`1"
                       && converted.ContainingNamespace?.ToDisplayString() == "System.Linq.Expressions";
            }

            return model.GetTypeInfo(node, cancellationToken).Type is { } type && ElementOf(type, "System.Linq", "IQueryable`1") is not null;
        }

        private static void Add(ITypeSymbol? type, Compilation compilation, SortedSet<string> found, SortedSet<string> suppressions)
        {
            if (type is null || type.SpecialType == SpecialType.System_String || ElementOf(type, "System.Collections.Generic", "IEnumerable`1") is not { } element)
            {
                return;
            }

            if (element.IsValueType && !IsCompiledIn(element) && IsNameable(element, compilation) && found.Add(SymbolHelpers.TypeOfName(element)))
            {
                // [Experimental] or [Obsolete(DiagnosticId = ...)] element types: the generated file suppresses their IDs (G-1).
                SymbolHelpers.CollectSuppressions(element, suppressions);
            }
        }

        /// <summary>
        /// The common value types (and their nullable forms) whose collection code the runtime compiles in; keep in sync with
        /// <c>CollectionFactory.CompiledIn</c>.
        /// </summary>
        private static bool IsCompiledIn(ITypeSymbol type)
        {
            type = SymbolHelpers.Unwrap(type);
            switch (type.SpecialType)
            {
                case SpecialType.System_Boolean:
                case SpecialType.System_Byte:
                case SpecialType.System_Int16:
                case SpecialType.System_Int32:
                case SpecialType.System_Int64:
                case SpecialType.System_Single:
                case SpecialType.System_Double:
                case SpecialType.System_Decimal:
                case SpecialType.System_DateTime:
                case SpecialType.System_Char:
                    return true;
            }

            return type is INamedTypeSymbol { ContainingType: null, Name: "Guid" or "DateTimeOffset" or "DateOnly" or "TimeOnly" or "TimeSpan" } named
                   && named.ContainingNamespace?.ToDisplayString() == "System";
        }

        /// <summary>The type argument of <paramref name="type"/> or of an interface it implements (e.g. <c>IEnumerable&lt;T&gt;</c>).</summary>
        private static ITypeSymbol? ElementOf(ITypeSymbol type, string ns, string metadataName)
        {
            if (Matches(type, ns, metadataName))
            {
                return ((INamedTypeSymbol)type).TypeArguments[0];
            }

            foreach (var @interface in type.AllInterfaces)
            {
                if (Matches(@interface, ns, metadataName))
                {
                    return @interface.TypeArguments[0];
                }
            }

            return null;
        }

        private static bool Matches(ITypeSymbol type, string ns, string metadataName)
            => type is INamedTypeSymbol { IsGenericType: true } named
               && named.OriginalDefinition.MetadataName == metadataName
               && named.ContainingNamespace?.ToDisplayString() == ns;

        /// <summary>
        /// Whether generated code (a top-level internal class of this assembly) can name the type as a type argument: not
        /// file-local, accessible, not <c>[Obsolete(error: true)]</c> (<see cref="SymbolHelpers.CanBeNamed"/>), and with no
        /// type parameter anywhere in its name, a generic containing type's included (<c>Repo&lt;T&gt;.Row</c>).
        /// </summary>
        private static bool IsNameable(ITypeSymbol type, Compilation compilation)
        {
            switch (type)
            {
                case INamedTypeSymbol named:
                    if (named.TypeKind == TypeKind.Error || named.IsRefLikeType || named.IsAnonymousType || SymbolHelpers.ContainsTypeParameter(named))
                    {
                        return false;
                    }

                    return named.TypeArguments.All(argument => IsNameable(argument, compilation)) && SymbolHelpers.CanBeNamed(named, compilation);
                case IArrayTypeSymbol array:
                    return IsNameable(array.ElementType, compilation);
                default:
                    // Type parameters, pointers, function pointers, dynamic.
                    return false;
            }
        }
    }
}
