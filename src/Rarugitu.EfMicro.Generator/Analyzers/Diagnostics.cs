using Microsoft.CodeAnalysis;

namespace Rarugitu.EfMicro.Generator.Analyzers
{
    /// <summary>EF Micro diagnostics (DIA-3). Documented in docs/diagnostics.md; messages match the runtime errors' intent.</summary>
    internal static class Diagnostics
    {
        private const string Category = "EfMicro";
        private const string HelpBase = "https://github.com/rarugitu/ef-micro/blob/main/docs/diagnostics.md#";

        public static readonly DiagnosticDescriptor EntityWithoutKey = new(
            "EFM1001",
            "Entity type has no primary key",
            "The entity type '{0}' has no primary key. Add an 'Id' or '{1}Id' property, configure one with [Key], [PrimaryKey] or HasKey, or mark the type keyless with [Keyless] or HasNoKey() (keyless types are read-only).",
            Category,
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "Every entity type needs a primary key or an explicit keyless configuration (MAP-1, MAP-8). The model fails to build at run time otherwise.",
            helpLinkUri: HelpBase + "efm1001",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        public static readonly DiagnosticDescriptor RelationshipWithoutForeignKey = new(
            "EFM1002",
            "Relationship has no explicit foreign key property",
            "The relationship between '{0}' and '{1}' (navigation '{2}') has no foreign key property. EF Micro requires an explicit FK property (no shadow FKs, REL-1): add '{3}' to '{0}', or configure it with HasForeignKey or [ForeignKey].",
            Category,
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "Without change tracking, EF Micro cannot maintain shadow foreign keys, so every relationship needs a foreign key property on the dependent entity (REL-1).",
            helpLinkUri: HelpBase + "efm1002",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        public static readonly DiagnosticDescriptor UnsupportedConcurrencyToken = new(
            "EFM1003",
            "Concurrency token on an ordinary business column",
            "The concurrency token '{0}' is an ordinary column of type '{1}'. Without change tracking there is no original value to compare, so EF Micro supports only database-generated tokens ([Timestamp]/IsRowVersion(), or PostgreSQL xmin) and int/long version counters ([ConcurrencyCheck] on an int or long property) (CON-4).",
            Category,
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "Model validation rejects concurrency tokens that would need a tracked original value (CON-4).",
            helpLinkUri: HelpBase + "efm1003",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        public static readonly DiagnosticDescriptor MultipleCollectionIncludes = new(
            "EFM1004",
            "Several collection navigations are included in one query",
            "This query includes {0} collection navigations in a single SQL statement, which multiplies the rows returned (cartesian explosion). Add AsSplitQuery() to load each collection in its own statement, or AsSingleQuery() to keep one statement deliberately (REL-5).",
            Category,
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "Single queries are the default, as in EF Core. Loading two or more collections in one statement returns the product of their sizes per root row (REL-5).",
            helpLinkUri: HelpBase + "efm1004");

        public static readonly DiagnosticDescriptor DatabaseFunctionOutsideQuery = new(
            "EFM1005",
            "Database function called outside a query",
            "MicroFunctions.{0} is translated to SQL and throws when it is called directly. Use it only inside a LINQ query lambda (an expression tree).",
            Category,
            DiagnosticSeverity.Info,
            isEnabledByDefault: true,
            description: "MicroFunctions methods have no client implementation (QRY-4).",
            helpLinkUri: HelpBase + "efm1005");

        public static readonly DiagnosticDescriptor CompositeKeyWithKeyAttributes = new(
            "EFM1006",
            "Composite key declared with several [Key] attributes",
            "The entity type '{0}' has [Key] on several properties ({1}). Use [PrimaryKey(...)] on the class or HasKey(e => new {{ ... }}) to define a composite key.",
            Category,
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "[Key] on several properties does not define the key order, so EF Micro rejects it, as EF Core does (MAP-7).",
            helpLinkUri: HelpBase + "efm1006",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        public static readonly DiagnosticDescriptor ConfigurationNotApplied = new(
            "EFM1007",
            "Entity type configuration is not applied automatically",
            "The configuration class '{0}' is not applied automatically ({1}), and this assembly does not apply it. Apply it in OnModelCreating with modelBuilder.ApplyConfiguration(...).",
            Category,
            DiagnosticSeverity.Info,
            isEnabledByDefault: true,
            description: "The source generator applies IEntityTypeConfiguration<T> classes it can instantiate on its own: non-abstract, non-generic, accessible to the assembly, with a parameterless constructor and no constructor with parameters (a class with one is meant to be created by the application) (MAP-3). Classes the assembly creates or applies itself are not reported.",
            helpLinkUri: HelpBase + "efm1007",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        public static readonly DiagnosticDescriptor ForeignTypeMappedByReflection = new(
            "EFM1010",
            "Type from another assembly is mapped partly by reflection",
            "The type '{0}' is declared in the assembly '{1}', which has no EF Micro generated code for it, and this project cannot see its private setters, backing fields or constructors. EF Micro reaches them by reflection. To generate code for the type, reference Rarugitu.EfMicro in '{1}' and declare a context there that reaches it.",
            Category,
            DiagnosticSeverity.Info,
            isEnabledByDefault: true,
            description: "The source generator describes a type completely only in the assembly that declares it: other assemblies see only its public and protected members. A context in another assembly gets generated accessors for those, and EF Micro uses reflection for the rest and for constructors (G-7). That works under JIT; with trimming it relies on the members kept for the entity types.",
            helpLinkUri: HelpBase + "efm1010",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        public static readonly DiagnosticDescriptor MappedByReflection = new(
            "EFM1009",
            "Type is mapped by reflection",
            "The {0} '{1}' is {2}, so the source generator cannot name it in generated code. EF Micro maps it by reflection, without generated accessors or constructors.",
            Category,
            DiagnosticSeverity.Info,
            isEnabledByDefault: true,
            description: "Generated code lives in other files of the assembly, so it can only name types those files can see (ARCHITECTURE.md §8). Other types work through the reflection fallback, which is slower to start and, when trimming, relies on the members kept by the generated preservation stub.",
            helpLinkUri: HelpBase + "efm1009",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        public static readonly DiagnosticDescriptor GenericContextConfigurationsNotApplied = new(
            "EFM1011",
            "Configuration classes are not applied to entity types bound to a context's type parameter",
            "The generic context '{0}' maps entity types through its type parameter(s) {1}, so the source generator cannot apply configuration classes to them automatically: {2}. Apply the ones it needs in OnModelCreating with modelBuilder.ApplyConfiguration(...).",
            Category,
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "The source generator applies IEntityTypeConfiguration<T> classes to the entity types a context reaches (MAP-3). For a generic context it knows only the types the context names itself, not the ones its type arguments bind at run time.",
            helpLinkUri: HelpBase + "efm1011",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        public static readonly DiagnosticDescriptor BaseContextConfigurationsNotApplied = new(
            "EFM1013",
            "Configuration classes of a base context in another assembly are not applied",
            "The context '{0}' derives from '{1}' in the assembly '{2}', but does not get the configuration classes applied automatically there, nor the query filters they set: {3}. Apply them in OnModelCreating of '{0}' or, for every derived context, of '{1}', with modelBuilder.ApplyConfiguration(...).",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "The source generator applies IEntityTypeConfiguration<T> classes only to the contexts of the assembly that declares them (MAP-3). A context derived in another assembly inherits the sets and OnModelCreating of its base context, but not these classes, so table names, keys and query filters such as tenant isolation are missing from its model.",
            helpLinkUri: HelpBase + "efm1013",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        public static readonly DiagnosticDescriptor FilterCapturesValue = new(
            "EFM1014",
            "Query filter captures a value",
            "The query filter captures '{0}' without reading it through the context. The model is built once, so every context would use the value of the first one. Read it through a field or property of the context, use a constant or a static member, or allow it with MicroFilter.Shared({0}) if it is the same for every context (FLT-3).",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "A query filter is built once, by the first instance of the context. Only what it reads through the context is read per instance. A captured variable, parameter or service keeps the value of the first instance, so a tenant filter would show every later request the first request's tenant. Building the model throws for such a filter.",
            helpLinkUri: HelpBase + "efm1014",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        private const string ClientEvaluationTitle = "Query runs code on the client";

        public static readonly DiagnosticDescriptor ClientEvaluation = new(
            "EFM1012",
            ClientEvaluationTitle,
            "'{0}' has no SQL translation, so it could only run on the client, for every row the query returns. Compute it from the loaded rows (ToListAsync(), then LINQ to Objects), or call AllowClientEvaluation() on the query to allow it (QRY-8).",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "A query computes its results in the database. Code without a SQL translation would need every row the query returns, and everything the code reads, to be loaded first. EF Micro runs it only where that is allowed: for one query with AllowClientEvaluation(), or for the project with the property EfMicroAllowClientEvaluation, which makes this a warning (QRY-8). A query that is not allowed throws at run time.",
            helpLinkUri: HelpBase + "efm1012");

        public static readonly DiagnosticDescriptor DelegateInQuery = new(
            "EFM1012",
            ClientEvaluationTitle,
            "'{0}' runs on the client, over all the rows of the query: its argument is a delegate, so this is LINQ to Objects. Pass a lambda or an Expression<Func<...>> to run it in the database, or call AsEnumerable() first to run it on the client on purpose (QRY-8).",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "The query operators that translate to SQL take expressions. With a delegate (a Func<...> variable or a method group) C# chooses the LINQ to Objects operator of the same name, which loads all the rows of the query so far (QRY-8).",
            helpLinkUri: HelpBase + "efm1012");

        public static readonly DiagnosticDescriptor ManyToManyNotSupported = new(
            "EFM1008",
            "Many-to-many relationship without a join entity",
            "The navigations '{0}.{1}' and '{2}.{3}' form a many-to-many relationship. Skip navigations are not supported; map an explicit join entity with two one-to-many relationships (REL-7).",
            Category,
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "EF Micro has no skip navigations; many-to-many relationships use an explicit join entity (REL-7).",
            helpLinkUri: HelpBase + "efm1008",
            customTags: WellKnownDiagnosticTags.CompilationEnd);
    }
}
