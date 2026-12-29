using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Rarugitu.EfMicro.Generator
{
    /// <summary>
    /// What the runtime cannot find out about positional records, whose constructor arguments queries read as members
    /// (<c>Select(o =&gt; new Row(o.Id, o.Name)).Where(r =&gt; r.Name == …)</c>).
    /// <list type="bullet">
    /// <item>The runtime recognizes them by the <c>Deconstruct</c> method the compiler adds. Trimming would remove it, so it is
    /// kept for every record that a query constructs, and for the records it derives from.</item>
    /// <item>A record can declare the property itself (<c>public string Name { get; init; } = Name.Trim();</c>) or pass another
    /// value to its base record. Compiled code does not show that, so such members are reported.</item>
    /// </list>
    /// </summary>
    internal static class RecordExtractor
    {
        /// <summary>An object creation with arguments inside a lambda or a query expression.</summary>
        public static bool IsConstructionCandidate(SyntaxNode node)
            => node is BaseObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: > 0 } && node.Ancestors().Any(CollectionElementExtractor.IsCandidate);

        /// <summary>The members to keep for the record that a query constructs, if <paramref name="context"/> is one.</summary>
        public static EquatableArray<PreservedMember> ExtractConstructed(GeneratorSyntaxContext context, CancellationToken cancellationToken)
        {
            var found = new List<PreservedMember>();
            if (context.SemanticModel.GetTypeInfo(context.Node, cancellationToken).Type is INamedTypeSymbol type && FindDeconstruct(type) is not null
                && context.Node.Ancestors().Any(n => CollectionElementExtractor.IsCandidate(n) && CollectionElementExtractor.IsQueryCode(n, context.SemanticModel, cancellationToken)))
            {
                for (INamedTypeSymbol? record = type.OriginalDefinition; record is not null && FindDeconstruct(record) is { } deconstruct; record = record.BaseType?.OriginalDefinition)
                {
                    var (typeName, assemblyName) = (SymbolHelpers.DynamicDependencyName(record), record.ContainingAssembly.Name);
                    found.Add(new PreservedMember("Deconstruct", typeName, assemblyName));

                    // An expression tree names the abstract property that an override implements, not the override.
                    found.AddRange(deconstruct.Parameters
                        .Where(p => record.GetMembers(p.Name).Any(m => m is IPropertySymbol { IsOverride: true }))
                        .Select(p => new PreservedMember(p.Name, typeName, assemblyName)));
                }
            }

            return found.ToEquatableArray();
        }

        public static bool IsDeclarationCandidate(SyntaxNode node) => node is RecordDeclarationSyntax { ParameterList.Parameters.Count: > 0 };

        /// <summary>The parameters of a positional record that may not be the value of the member with their name.</summary>
        public static EquatableArray<RecordMemberModel> ExtractChangedMembers(GeneratorSyntaxContext context, CancellationToken cancellationToken)
        {
            var declaration = (RecordDeclarationSyntax)context.Node;
            if (context.SemanticModel.GetDeclaredSymbol(declaration, cancellationToken) is not { } type)
            {
                return EquatableArray<RecordMemberModel>.Empty;
            }

            List<RecordMemberModel>? found = null;
            foreach (var parameter in declaration.ParameterList!.Parameters)
            {
                var name = parameter.Identifier.ValueText;
                var member = type.GetMembers(name).FirstOrDefault(m => m is IPropertySymbol or IFieldSymbol);
                var isKept = member is not null
                    ? member.DeclaringSyntaxReferences.All(r => r.GetSyntax(cancellationToken) is ParameterSyntax)
                    : IsPassedToBase(declaration, name, context.SemanticModel, cancellationToken);
                if (!isKept)
                {
                    (found ??= []).Add(new RecordMemberModel(SymbolHelpers.ReflectionName(type), name));
                }
            }

            return found?.ToEquatableArray() ?? EquatableArray<RecordMemberModel>.Empty;
        }

        /// <summary>Whether the parameter is passed unchanged to the parameter of the same name of the base record's primary constructor.</summary>
        private static bool IsPassedToBase(RecordDeclarationSyntax declaration, string name, SemanticModel model, CancellationToken cancellationToken)
        {
            if (declaration.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault() is not { } call
                || model.GetSymbolInfo(call, cancellationToken).Symbol is not IMethodSymbol constructor
                || FindDeconstruct(constructor.ContainingType) is not { } positions
                || !positions.Parameters.Select(p => p.Type).SequenceEqual(constructor.Parameters.Select(p => p.Type), SymbolEqualityComparer.Default))
            {
                return false;
            }

            var arguments = call.ArgumentList.Arguments;
            for (var i = 0; i < arguments.Count; i++)
            {
                var target = arguments[i].NameColon?.Name.Identifier.ValueText ?? (i < constructor.Parameters.Length ? constructor.Parameters[i].Name : null);
                if (target == name)
                {
                    var value = arguments[i].Expression;
                    while (value is PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } forgiven)
                    {
                        value = forgiven.Operand;
                    }

                    return value is IdentifierNameSyntax identifier && identifier.Identifier.ValueText == name;
                }
            }

            return false;
        }

        /// <summary>The <c>Deconstruct</c> method that the compiler adds to a positional record. A hand-written one is something else.</summary>
        private static IMethodSymbol? FindDeconstruct(INamedTypeSymbol type)
            => type.GetMembers("Deconstruct").OfType<IMethodSymbol>().FirstOrDefault(m =>
                m is { IsStatic: false, DeclaredAccessibility: Accessibility.Public }
                && (m.IsImplicitlyDeclared || SymbolHelpers.HasAttribute(m, "System.Runtime.CompilerServices", "CompilerGeneratedAttribute")));
    }
}
