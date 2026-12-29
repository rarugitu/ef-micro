using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Rarugitu.EfMicro.Generator
{
    /// <summary>
    /// EF Micro source generator (ARCHITECTURE.md §8). For every class deriving from <c>MicroContext</c> it emits:
    /// <list type="bullet">
    /// <item>a <c>GeneratedEntityInfo&lt;T&gt;</c> per entity and complex type reachable from the context's <c>MicroSet&lt;T&gt;</c>
    /// properties and <c>Entity&lt;T&gt;()</c> calls (typed accessors with <c>[UnsafeAccessor]</c> for non-public members,
    /// constructor candidates, collection factories, nullability);</item>
    /// <item>a <c>GeneratedContextInfo&lt;TContext&gt;</c> with the sets, their initializers and the discovered
    /// <c>IEntityTypeConfiguration&lt;T&gt;</c> classes for the types the context reaches;</item>
    /// <item>one registration per value type that queries may project into collections (NativeAOT, see
    /// <see cref="CollectionElementExtractor"/>).</item>
    /// <item>what identifies the positional records that queries construct, and their members that are not a constructor
    /// argument (see <see cref="RecordExtractor"/>).</item>
    /// </list>
    /// Everything else registers with <c>Rarugitu.EfMicro.Internal.GeneratedCodeRegistry</c> from <c>[ModuleInitializer]</c>s.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class MicroSourceGenerator : IIncrementalGenerator
    {
        /// <inheritdoc />
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            // Generated code needs the registry (core library) and module initializers (.NET 5+).
            var enabled = context.CompilationProvider.Select(static (compilation, _) =>
                compilation.GetTypeByMetadataName("Rarugitu.EfMicro.Internal.GeneratedCodeRegistry") is not null
                && compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.ModuleInitializerAttribute") is not null);

            var contexts = context.SyntaxProvider
                .CreateSyntaxProvider(
                    static (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
                    static (syntaxContext, cancellationToken) => ModelExtractor.TryExtractContext(syntaxContext, cancellationToken))
                .Where(static model => model is not null)
                .Select(static (model, _) => model!)
                .Collect()
                .Select(static (models, _) => models
                    .GroupBy(m => m.FullyQualifiedName, StringComparer.Ordinal)
                    .Select(g => g.First())
                    .OrderBy(m => m.FullyQualifiedName, StringComparer.Ordinal)
                    .ToEquatableArray());

            var configurations = context.SyntaxProvider
                .CreateSyntaxProvider(
                    static (node, _) => node is TypeDeclarationSyntax { BaseList: not null } and not InterfaceDeclarationSyntax,
                    static (syntaxContext, cancellationToken) => ConfigurationExtractor.TryExtract(syntaxContext, cancellationToken))
                .Where(static model => model is not null)
                .Select(static (model, _) => model!)
                .Collect()
                .Select(static (models, _) => models
                    .GroupBy(m => m.FullyQualifiedName, StringComparer.Ordinal)
                    .Select(g => g.First())
                    .OrderBy(m => m.FullyQualifiedName, StringComparer.Ordinal)
                    .ToEquatableArray());

            // One output per context, with the configurations that apply to it. A context generated code cannot describe
            // (generic, not nameable, or with a set of a type that is not) gets only its configurations registered.
            var contextOutputs = contexts
                .Combine(configurations)
                .SelectMany(static (pair, _) => pair.Left
                    .Select(c => new ContextOutput(c, SelectConfigurations(c, pair.Right)))
                    .Where(o => o.Context.CanRegister || o.Configurations.Count > 0)
                    .ToImmutableArray())
                .Combine(enabled);

            context.RegisterSourceOutput(contextOutputs, static (spc, pair) =>
            {
                if (pair.Right)
                {
                    var (model, applied) = (pair.Left.Context, pair.Left.Configurations);
                    spc.AddSource(SourceEmitter.ContextHintName(model), SourceEmitter.EmitContext(model, applied.Items));
                }
            });

            // One output per entity or complex type, shared by every context that reaches it.
            var entityOutputs = contexts
                .SelectMany(static (models, _) => MergeEntities(models))
                .Combine(enabled);

            context.RegisterSourceOutput(entityOutputs, static (spc, pair) =>
            {
                if (pair.Right)
                {
                    spc.AddSource(SourceEmitter.EntityHintName(pair.Left), SourceEmitter.EmitEntity(pair.Left));
                }
            });

            // One module initializer registers every entity and complex type of the assembly (cold start: one method to
            // JIT-compile instead of one per type).
            var entityRegistrations = contexts
                .Select(static (models, _) => MergeEntities(models).Where(e => e.IsAccessible).ToEquatableArray())
                .Combine(enabled);

            context.RegisterSourceOutput(entityRegistrations, static (spc, pair) =>
            {
                if (pair.Right && pair.Left.Count > 0)
                {
                    spc.AddSource(SourceEmitter.EntityRegistrationsHintName, SourceEmitter.EmitEntityRegistrations(pair.Left.Items));
                }
            });

            // Value types that queries may project into collections, for NativeAOT (one output per assembly).
            var collectionElements = context.SyntaxProvider
                .CreateSyntaxProvider(
                    static (node, _) => CollectionElementExtractor.IsCandidate(node),
                    static (syntaxContext, cancellationToken) => CollectionElementExtractor.Extract(syntaxContext, cancellationToken))
                .Where(static model => model.Types.Count > 0)
                .Collect()
                .Select(static (found, _) => new CollectionElementsModel(
                    found.SelectMany(m => m.Types).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToEquatableArray(),
                    found.SelectMany(m => m.SuppressedDiagnostics).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToEquatableArray()))
                .Combine(enabled);

            context.RegisterSourceOutput(collectionElements, static (spc, pair) =>
            {
                if (pair.Right && pair.Left.Types.Count > 0)
                {
                    spc.AddSource(SourceEmitter.CollectionElementsHintName, SourceEmitter.EmitCollectionElements(pair.Left));
                }
            });

            // Positional records that queries construct: what identifies them must survive trimming.
            var constructedRecords = context.SyntaxProvider
                .CreateSyntaxProvider(
                    static (node, _) => RecordExtractor.IsConstructionCandidate(node),
                    static (syntaxContext, cancellationToken) => RecordExtractor.ExtractConstructed(syntaxContext, cancellationToken))
                .Where(static members => members.Count > 0)
                .Collect()
                .Select(static (found, _) => found
                    .SelectMany(m => m)
                    .Distinct()
                    .OrderBy(m => m.AssemblyName, StringComparer.Ordinal).ThenBy(m => m.TypeName, StringComparer.Ordinal).ThenBy(m => m.Name, StringComparer.Ordinal)
                    .ToEquatableArray())
                .Combine(enabled);

            context.RegisterSourceOutput(constructedRecords, static (spc, pair) =>
            {
                if (pair.Right && pair.Left.Count > 0)
                {
                    spc.AddSource(SourceEmitter.ConstructedRecordsHintName, SourceEmitter.EmitConstructedRecords(pair.Left.Items));
                }
            });

            // Members of positional records that may not be the constructor argument of their name.
            var recordMembers = context.SyntaxProvider
                .CreateSyntaxProvider(
                    static (node, _) => RecordExtractor.IsDeclarationCandidate(node),
                    static (syntaxContext, cancellationToken) => RecordExtractor.ExtractChangedMembers(syntaxContext, cancellationToken))
                .Where(static members => members.Count > 0)
                .Collect()
                .Select(static (found, _) => found
                    .SelectMany(m => m)
                    .Distinct()
                    .OrderBy(m => m.TypeName, StringComparer.Ordinal).ThenBy(m => m.MemberName, StringComparer.Ordinal)
                    .ToEquatableArray())
                .Combine(enabled);

            context.RegisterSourceOutput(recordMembers, static (spc, pair) =>
            {
                if (pair.Right && pair.Left.Count > 0)
                {
                    spc.AddSource(SourceEmitter.RecordMembersHintName, SourceEmitter.EmitRecordMembers(pair.Left.Items));
                }
            });
        }

        /// <summary>
        /// The configuration classes applied to a context automatically (MAP-3, S-2): for each entity type the context reaches
        /// and does not configure by hand with a configuration class, every applicable class for that type, in ordinal order
        /// of the classes' full names (so the last one wins where they conflict; <c>OnModelCreating</c> runs after all of them).
        /// </summary>
        private static EquatableArray<AppliedConfiguration> SelectConfigurations(ContextModel context, EquatableArray<ConfigurationModel> configurations)
        {
            var reachable = new HashSet<string>(context.ReachableTypes, StringComparer.Ordinal);
            var manual = new HashSet<string>(context.ManuallyConfiguredEntities, StringComparer.Ordinal);
            var result = new List<AppliedConfiguration>();
            foreach (var configuration in configurations)
            {
                if (!configuration.CanApply)
                {
                    continue;
                }

                var entityTypes = configuration.EntityTypes.Where(t => reachable.Contains(t) && !manual.Contains(t)).ToEquatableArray();
                if (entityTypes.Count > 0)
                {
                    result.Add(new AppliedConfiguration(configuration, entityTypes));
                }
            }

            return result.ToEquatableArray();
        }

        private static ImmutableArray<EntityModel> MergeEntities(EquatableArray<ContextModel> contexts)
        {
            var result = new SortedDictionary<string, EntityModel>(StringComparer.Ordinal);
            foreach (var context in contexts)
            {
                foreach (var entity in context.Entities)
                {
                    result[entity.FullyQualifiedName] = entity;
                }
            }

            return result.Values.ToImmutableArray();
        }

        private sealed record ContextOutput(ContextModel Context, EquatableArray<AppliedConfiguration> Configurations);
    }
}
