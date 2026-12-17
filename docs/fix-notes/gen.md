# Fix notes: gen area (generator, analyzers, packaging, CI)

Notes for the docs agent. Each section: the doc change needed, the behavior decision, and differences from EF Core
that belong in PRD §11.

## S-2 + G-4: which configuration classes the generator applies

**Behavior now.**

- The generator still applies `IEntityTypeConfiguration<T>` classes automatically (MAP-3, option (a)), per context and
  per entity type: for each entity type `T` the context reaches, every applicable configuration class for `T` declared in
  the context's assembly, **unless the context configures `T` by hand with a configuration class**. Then no class is
  applied automatically for `T` in that context (other contexts are not affected).
- Applicable = non-abstract, non-generic, nameable, with a parameterless constructor **and no constructor with
  parameters** (review round): a class with any constructor taking parameters (a primary constructor included; a
  record's compiler-generated copy constructor does not count) is meant to be created by the application, so it is never
  applied automatically and EFM1007 reports it (reason "it has a constructor with parameters, so the application is
  expected to create it") unless the assembly creates or applies it.
- "By hand" means any form the generator can follow in the source of the context, its base contexts, and helper or
  extension methods in the same project that they call with the `ModelBuilder` or an `EntityTypeBuilder<T>` (up to 3 calls
  deep): `modelBuilder.ApplyConfiguration(x)` with any argument (literal `new X()`, variable, field, factory method,
  `IEntityTypeConfiguration<T>`-typed value; `T` comes from the argument's static type or the explicit type argument), or
  a direct `x.Configure(modelBuilder.Entity<T>())` call. A type parameter of a generic base context is resolved to the
  derived context's type argument. A base context's `OnModelCreating` counts only while it actually runs: when the
  context (or a context between) overrides `OnModelCreating` without calling `base.OnModelCreating(...)`, the bases'
  hand applications don't count for it (review round; before, `ReportingDb : ShopDb` with an empty override lost the
  class entirely).
- The scan is per method body, not per execution path: a hand application inside one branch of a shared helper (e.g.
  `if (archive) b.ApplyConfiguration(new ArchiveConfig())` in a helper every context calls) marks the entity type as
  configured by hand for **every** context that calls the helper, so none of them gets the automatic classes for it.
- Run-time safety net (review round: narrowed): `ModelBuilder.ApplyConfiguration` skips a call only when the generated
  code already applied that configuration class to that entity type for this context, i.e. the context applies an
  automatically applied (parameterless) class again in a form the generator cannot see (a delegate, a method in another
  assembly, deeper than 3 calls); `Configure` then does not run twice. Every application the user makes otherwise runs,
  as in EF Core, including the same class twice or two instances with different constructor arguments. A hidden
  **direct** `x.Configure(builder)` call of an automatically applied class is not covered and runs it a second time.
- When several classes configure one entity type in one context, they are applied in ordinal order of their fully
  qualified names (`global::Ns.AConfig` before `global::Ns.BConfig`); where they conflict the last one wins.
  `OnModelCreating` runs after all of them, so its Fluent calls win.
- Contexts the generator cannot register fully now get their configuration classes applied too (Repro B): generic
  contexts (registered by generic type definition, for every construction), contexts generated code cannot name (private
  nested, `file`-local), and contexts with a `MicroSet<T>` of a type it cannot name (private nested entity). Their sets
  are still discovered and initialized by reflection. Generic contexts are now extracted: the types they reach get
  generated entity code, which they did not before.
- New warning **EFM1011** (compilation end): a generic context with a `MicroSet<T>` whose `T` is a type parameter. The
  generator can't know which entity types `T` binds at run time, so the message names the context, the type
  parameter(s), and the applicable configuration classes (in the context's assembly, entity type satisfying the
  parameter's constraints, not otherwise reached or applied by hand) that are therefore not applied automatically.
- **EFM1007** is now reported only when the class is also not applied by hand anywhere in the assembly: no
  `new X(...)`, no `ApplyConfiguration(x)` with an argument of type `X`, no `x.Configure(...)` on an `X`. It is now a
  compilation-end diagnostic (full builds and solution-wide analysis, like EFM1001). Title "Entity type configuration is
  not applied automatically"; message: "The configuration class '{0}' is not applied automatically ({1}), and this
  assembly does not apply it. Apply it in OnModelCreating with modelBuilder.ApplyConfiguration(...)." New reason: a
  constructor with parameters.

**Docs to change.**

- `docs/diagnostics.md` EFM1007: replace "When a context applies a configuration itself with `ApplyConfiguration(new
  X())`, the generator doesn't apply that class a second time." with the per-entity rule above (any form, base contexts,
  helpers; the context gets no automatic class for that entity type). Add that EFM1007 disappears once the assembly
  creates or applies the class, and that it is a compilation-end diagnostic (add it to the list in the intro paragraph
  with EFM1001-EFM1003, EFM1006, EFM1008). Document the order (ordinal by full name, last wins), that classes with a
  constructor taking parameters are never applied automatically, and the run-time rule (a repeat of an automatically
  applied class is skipped; user applications always run).
- `docs/diagnostics.md`: new section and table row for **EFM1011** (Warning) "Configuration classes are not applied to
  entity types bound to a context's type parameter".
- `README.md` (configuration section) and `docs/PRD.md` MAP-3: state the rule (auto-apply per context and entity type,
  skipped for entity types the context configures by hand; order; `OnModelCreating` wins; works for generic and
  non-nameable contexts; EFM1011 for type-parameter sets).
- `docs/ARCHITECTURE.md` §8: `applyConfigurations` description ("Classes the context applies itself
  (`ApplyConfiguration(new X())`) are skipped" → entity types the context configures by hand in any form get no automatic
  class); new `GeneratedCodeRegistry.RegisterContextConfigurations(Type contextType, Action<ModelBuilder>)` for contexts
  that cannot be registered (generic definition, `Type.GetType(name)` for non-nameable ones); "It generates nothing
  unless ... some non-abstract, non-generic class derives from MicroContext" → generic contexts count too (their types
  are generated, the context is not registered).
- `docs/PRD.md` §11 (differences from EF Core): EF Core has no automatic application (only
  `ApplyConfigurationsFromAssembly`, which applies every class to every model); in EF Micro an `ApplyConfiguration` call
  of a class the generator already applied automatically for that context and entity type does nothing (EF Core would
  run `Configure` again). User applications are otherwise the same as in EF Core.

**Remaining limitation.** A context that applies a class by hand only through a form the generator cannot follow also
gets the other automatically applied classes for that entity type (the S-2 leak remains possible for those forms:
delegates, methods in referenced assemblies, more than 3 helper calls deep). Documented rule: apply configurations in
`OnModelCreating` or in helpers in the same project.

## G-1: valid code the generator broke

**Behavior now.**

- Types generated code cannot name are mapped by reflection, never named in generated code: `file`-local types (and
  types nested in them), private/protected nested types, and `[Obsolete(..., error: true)]` types. Entity and complex
  types of that kind get only the `[DynamicDependency]` preservation stub (by runtime name). A `file`-local context gets
  its configuration classes registered through `Type.GetType("<runtime name>")` (see S-2) and its sets are discovered by
  reflection. A `file`-local configuration class is not applied automatically.
- New info diagnostic **EFM1009** "Type is mapped by reflection" (compilation end) for each context or reachable type
  the generator cannot name, with the reason (file-local / private or protected nested / obsolete as error).
- EFM1007 has a new reason: "it is file-local, so generated code cannot name it".
- `[NotMapped]` members get no generated accessor and are not followed for reachability. If the Fluent API maps such a
  member anyway, it uses the reflection accessor.
- Mapped `[Obsolete(..., error: true)]` members (property or accessor) are read and written through `[UnsafeAccessor]`s,
  which don't name them (no CS0619); same for `[Obsolete(error: true)]` constructors (already) and parameterless
  constructors of configuration classes.
- Diagnostics raised by using `[Experimental("ID")]` or `[Obsolete(DiagnosticId = "ID")]` symbols (on the member, its
  accessors, its type and type arguments, containing types, assembly/module) are suppressed with
  `#pragma warning disable ID` in the generated file only. Review round: also those of the entity's and context's base
  types (accessors of inherited members name the declaring base type, e.g. an `[Experimental]` `EntityBase` with
  `Id { get; private set; }`), of generic base classes' constraint types (generic accessor classes repeat the
  constraints), and of the element types in `EfMicro.CollectionElements.g.cs` (G-2 section).
- Review round: a `MicroSet<T>` property of the context marked `[Obsolete(..., error: true)]` (or with such an accessor)
  is initialized through `[UnsafeAccessor]`s of its accessors instead of `context.Prop` (CS0619 in the context file); if
  `[UnsafeAccessor]` is not available the set is left to the reflection fallback.
- Generated class and file (hint) names keep at most the last 80 characters of the sanitized type name, plus the FNV hash
  of the full name, so `EmitCompilerGeneratedFiles` never hits the file name length limit (CS0016).

**Docs to change.**

- `docs/diagnostics.md`: new section and table row for **EFM1009** (Info). EFM1007's list of conditions: add "is not
  `file`-local".
- `docs/ARCHITECTURE.md` §8 "Generator rules": the list of types without accessors becomes "private/protected nested,
  `file`-local or `[Obsolete(error: true)]` types, generic or abstract types"; mention EFM1009; `[NotMapped]` members have
  no generated accessor; obsolete-as-error members use `[UnsafeAccessor]`; experimental/obsolete diagnostic IDs are
  suppressed per generated file; long names are shortened.

## G-3: `[DynamicDependency]` for types generated code cannot name

**Behavior now.** The preservation stub names the type as `Namespace.Outer.Inner` (nested types separated by '.'). A
NativeAOT publish (`-r linux-arm64`, .NET 10 ILC) of a throwaway app confirmed: `"NsA.Plus+Inner"` gives
`IL2036 Unresolved type` and the type's members are trimmed; `"NsA.Dot.Inner"` resolves and keeps its properties and
constructors; a `file`-local type's metadata name (`NsA.<File>F<hash>__Name`) resolves too. The `typeof` overload is not
usable there: the stub exists only for types generated code cannot name.

**Docs to change.** `docs/ARCHITECTURE.md` §8 "Generator rules" mentions the stub; no wording change needed beyond G-1.

## M-4 (generator side): members declared on base classes

**Behavior now (generator).**

- Private/protected/init setters, private getters and backing fields (get-only auto-properties, `_name` fields) declared
  on a **generic base class** in the context's assembly get generated `[UnsafeAccessor]`s. The runtime resolves an
  accessor for a member of a constructed generic type only when it is declared in a generic class whose type parameters
  (and constraints) match the declaring type's definition, with the signature written in those parameters (a closed
  `EntityBase<int>` signature fails with `MissingMethodException`). The generator emits one nested
  `private static class Setter_Id<TKey> where TKey : ...` per such member and calls it as `Setter_Id<int>.Invoke(e, v)`.
  Checked under JIT (tests) and with a NativeAOT publish (no ILC warnings, values set). If the type parameter names
  collide (`Outer<T>.Base<T>`) the member falls back to reflection.
- Members declared on a **base class from another assembly** whose setter or backing field the generator cannot see
  (private members are not imported from metadata) are left out of the generated member list, so the runtime reflects
  over them. Before, the generator described them as not settable (`CanSet = false`), which made the model invalid
  ("No usable constructor ... Id") even with a correct reflection fallback. Visible protected setters and protected
  `_name` fields still get `[UnsafeAccessor]`s. The runtime side (finding the base class's private setter/backing field
  through `DeclaringType`) is the model agent's part of M-4; the two must be merged together for the cross-assembly
  case to work end to end.

**Docs to change.** `docs/PRD.md` MAP-6 and `docs/ARCHITECTURE.md` §8 (Properties: "[UnsafeAccessor] for
private/protected/init setters ...") : add "including members declared on generic base classes (through a generic
accessor class); members of base classes from other assemblies that the generator cannot see use reflection".

## A-4: driver dependencies of the 10.x packages

**Behavior now.** `Rarugitu.EfMicro.PostgreSql` 10.x depends on `Npgsql` 10.0.4 (latest 10.0.x; the version
`Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4 uses) instead of 11.0.0. `Rarugitu.EfMicro.SqlServer` 10.x depends on
`Microsoft.Data.SqlClient` 6.1.8 (what `Microsoft.EntityFrameworkCore.SqlServer` 10.0.16 depends on) instead of 8.0.0.
Both are minimum versions (NuGet default), like EF Core's own dependencies. Checked: `dotnet list package
--include-transitive` on both providers and a packed consumer app that also references
`Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4 and `Microsoft.EntityFrameworkCore.SqlServer` 10.0.16 resolves Npgsql
10.0.4, SqlClient 6.1.8 and `Microsoft.Extensions.*` 10.0.16; nothing 11.x. Nuspecs: PostgreSql → `Npgsql 10.0.4`,
SqlServer → `Microsoft.Data.SqlClient 6.1.8`. The `Microsoft.Bcl.Cryptography` security pin is removed: SqlClient 6.1.8
does not depend on it, and `dotnet list package --vulnerable --include-transitive` reports nothing without it. All code
builds against the older drivers and the full suite passes (PostgreSQL integration tests on Npgsql 10.0.4; SQL Server
tests run only in CI, so SqlClient 6.1.8 at run time is confirmed only there).

**Rule (for RELEASING.md / README "Packages").** Each package major follows the .NET major, and so do the driver
majors: the 10.x packages use the driver majors EF Core 10 uses (Npgsql 10, SqlClient 6.1); the 11.x packages move to
the EF Core 11 ones.

**Docs to change.** README and `docs/PRD.md` wherever the driver versions are named (Npgsql 11 / SqlClient 8 → Npgsql
10.0.x / SqlClient 6.1.x for the 10.x packages); `docs/RELEASING.md` if it mentions the crypto pin.

## G-6: analyzer false positives

**Behavior now.**

- **Generic Fluent configuration (EFM1001, EFM1002, EFM1006, EFM1008).** Configuration on `EntityTypeBuilder<T>` (or
  other builders) with `T` a type parameter — generic base configuration classes, generic extensions on
  `EntityTypeBuilder<T>`, generic helpers taking `ModelBuilder` — is followed to the type arguments the code passes for
  `T`: base types of classes, `new X<Thing>()`, generic method calls and method groups (`Helpers.Key<Thing>`), `typeof`,
  transitively through further type parameters. If a type parameter used in key/ignore configuration has no type
  argument the analyzer can see (e.g. called through reflection), the model checks (EFM1001/1002/1006/1008) are skipped
  for the compilation; if one used in foreign-key/relationship configuration is not followed, only the relationship
  checks (EFM1002/1008) are skipped.
- **EFM1003.** A token is accepted when the same property is made store-generated anywhere in the Fluent configuration
  (`ValueGeneratedOnAddOrUpdate()`/`IsRowVersion()` in another statement or on another builder for the same property),
  or carries `[Timestamp]`/`[DatabaseGenerated(Computed)]` while the token itself is configured fluently. A
  `PropertyBuilder` held in a local variable is followed to its `Property(...)` initializer, and the message names the
  property (`Item.Name`, no longer "the property"). A builder the analyzer cannot tie to one property (a parameter, a
  field, a generic entity type) is not reported; a store-generated configuration on such a builder suppresses the
  `[ConcurrencyCheck]` check for properties of that CLR type.
- **EFM1004.** The included path ignores the lambda parameter name and the operators of a filtered Include
  (`c => c.Orders` = `x => x.Orders.Where(...)`). The check runs only for a query built and run in one expression (an
  executing operator such as `ToListAsync`/`Count`, `foreach`, or passed as a plain `IEnumerable`); a query stored in a
  variable, returned, or passed on as an `IQueryable` is not reported, since `AsSplitQuery()`/`AsSingleQuery()` can still
  be applied there.
- **EFM1008 / EFM1002.** A navigation paired with `HasOne/HasMany(...).WithOne/WithMany(...)` uses that inverse (or
  none: `WithOne()`), so two one-to-many relationships in opposite directions are no longer taken for a many-to-many.
  A relationship whose `HasOne/HasMany` call cannot be followed (builder in a parameter/field, navigation not a simple
  lambda or string) skips the relationship checks for both entity types.
- EFM1007 (applied by hand) was fixed with S-2.

**Docs to change.** `docs/diagnostics.md`: the intro already promises bail-out; add to EFM1004 "reported when the query
is built and run in one expression; a query returned or stored as an `IQueryable` is not checked", and to EFM1003 that
fluent tokens are checked together with store-generated configuration elsewhere.

## G-7: entities from other assemblies

**Behavior now.** New Info diagnostic **EFM1010** ("Type from another assembly is mapped partly by reflection"), reported
at compilation end on the context that reaches the type (once per type): a class declared in another assembly that has
no `Rarugitu.EfMicro.Generated.EntityInfo_*` of its own for it. The message names the type and its assembly.

**Decision (deviates from the task wording).** The task asked the message to suggest "referencing the package in the
domain project". That alone generates nothing: the generator describes only types reached from a context declared in
the same project (a project with no context gets no entity code). The message therefore says: "reference
Rarugitu.EfMicro in '<assembly>' and declare a context there that reaches it". When that is done, the domain assembly's
complete registration replaces the partial one (ARCHITECTURE §8), and EFM1010 is not reported (tested). Making a bare
package reference enough would need a new way to tell the generator which types to describe (e.g. an assembly attribute
listing entity types, or describing every type configured by an `IEntityTypeConfiguration<T>` in that project) — a
feature, not done here.

**Known runtime caveat (not changed).** Under JIT, a domain assembly's `[ModuleInitializer]` runs only when code in
that assembly first runs, which may be after the model is built; the partial registration (plus reflection) is then
used. That still works. Under NativeAOT module initializers run at startup, so the complete registration is in place.
If this should be deterministic, `GeneratedCodeRegistry.FindEntity` could call
`RuntimeHelpers.RunModuleConstructor(type.Module.ModuleHandle)` once per module before falling back (core change, owner
of the registry to decide).

**Docs to change.** `docs/diagnostics.md`: add EFM1010 to the table and a section (Info; what falls back: constructors and
members whose setter/backing field is private; remedy as above; suppress with `dotnet_diagnostic.EFM1010.severity =
none`). README (task asks for it): a short "Entities in another project" note: the context's project gets generated
accessors only for visible members; for full generated code (trimming/NativeAOT without reflection), the project that
declares the entities must reference Rarugitu.EfMicro and declare a context.

## G-8: packaging and build hygiene

**Done.**

- `AnalyzerReleases.Shipped.md` lists EFM1001–EFM1008 under `## Release 10.0.0` (the `10.0.0-alpha.0.n` prereleases
  published from main; the release-tracking format rejects a prerelease suffix in the header, so a comment says so).
  EFM1009, EFM1010, EFM1011 (new in this round) stay in `Unshipped.md`. At each release, move Unshipped rules into a new
  `## Release x.y.z` section.
- The generator is versioned as the `Rarugitu.EfMicro` package: its project sets
  `EfMicroPackageTargetFramework=net10.0`, and `Directory.Build.targets` gives it the same MinVer minimum and the same
  major-version check as the packages (assembly version 10.0.0.0 instead of 0.0.0.0, informational version = package
  version). **When the core moves to net11.0, change `EfMicroPackageTargetFramework` in the generator project too**
  (a tag build fails otherwise) — worth a line in RELEASING.md.
- Generated code is stamped `[GeneratedCode("Rarugitu.EfMicro.Generator", "<package version>")]` (the informational
  version without `+sha`), not `"1.0.0"`. Generator snapshots now contain `{version}` (the test scrubs it).
- The packed README is a copy of the repository README with every relative Markdown link made absolute
  (`$(PackageProjectUrl)/blob/main/...`), made at pack time (`EfMicroPackageReadme` target), so `[MIT](LICENSE)` works on
  nuget.org and future relative links in README are covered too. README.md itself is unchanged.

**Recommendations only (not changed).**

- `InternalsVisibleTo` for `Rarugitu.EfMicro.Tests` / `Rarugitu.EfMicro.IntegrationTests` ships in the core DLL. The
  assemblies are not strong-named, so any assembly with that name can see internals. Options: (a) keep (common in OSS;
  internals are unsupported API anyway); (b) strong-name sign the packages and add the public key to the IVT entries;
  (c) drop IVT in packed builds and test internals through a separate test-only build — costly. Recommended: (a) now,
  (b) if/when the packages are signed.
- `EnablePackageValidation` without `PackageValidationBaselineVersion` checks only the package's own consistency. Once
  `10.0.0` is released, set `<PackageValidationBaselineVersion>10.0.0</PackageValidationBaselineVersion>` (bump with each
  release) so breaking API changes within the major fail the pack. Not for the alpha series (API still changing).

**Docs to change.** `docs/RELEASING.md`: the generator version note above, the Unshipped→Shipped step in "Making a
release", and the package validation baseline step after the first stable release.

## R-2: CI rough edges

**Done (`.github/workflows/ci.yml`).** Third-party actions are pinned by full commit SHA with the tag in a comment
(looked up with `gh api repos/<owner>/<repo>/commits/<tag>`): `actions/setup-dotnet` v4.3.1, `actions/upload-artifact`
v4.6.2, `actions/download-artifact` v4.3.0, `NuGet/login` v1.2.0 (the one in the job with `id-token: write`). The
`publish` job's `if:` starts with `github.repository == 'rarugitu/ef-micro'`, so forks no longer get a failing publish
job. The job name `ci` and the SHA-256 checkout step are unchanged. Only CI itself can confirm the workflow (no local
runner here); the YAML parses and the job names are unchanged.

**Recommendations (not changed).**

- Keep the pins current: a `.github/dependabot.yml` with `package-ecosystem: github-actions` updates SHA pins and their
  comments.
- Queued `main` runs: `concurrency` with `cancel-in-progress: false` still lets a newer queued run replace an older
  *pending* one in the same group, so not every `main` commit gets a prerelease. If every commit must publish, give
  `main` runs a per-commit group (`ci-${{ github.ref }}-${{ github.sha }}` for main/tags); otherwise document that
  only the latest queued main commit is published.
- The SDK 11 compiler builds everything (`11.0.x` is installed next to `10.0.x`, and the newest SDK wins). To check
  that a .NET 10-only consumer can build, add a `global.json` (or a separate step with only `10.0.x`) that builds the
  packages / runs the package smoke test with SDK 10.
- MinVer accepts an upper-case `V10.2.0` tag (its prefix match ignores case), which the `v*` tag ruleset does not
  protect: add `V*` to the tag ruleset (admin setting).
- The NativeAOT sample runs only against PostgreSQL; README claims SQL Server AOT was tested. Either add a SQL Server
  AOT run (the job already pulls the SQL Server image) or reword README (docs agent, D-18).

## R-1: `nuget` environment protection (notes only; needs a repository admin)

No code change. A repository admin must, in *Settings → Environments → nuget*: restrict deployment branches and tags to
`main` and `v*` ("Selected branches and tags"), and add required reviewers. Until then a branch that edits the workflow
gets the `nuget` environment and `id-token: write`. **Docs to change:** `docs/RELEASING.md` "One-time setup" must list
both as **required** steps (not "Recommended/optionally"), next to Trusted Publishing; and D-20 ("other branches never
publish") is true only once the environment restriction is in place. The `github.repository` check added in R-2 does
not replace this (it only keeps forks out).

## A-4 follow-up (orchestrator, found when merging)

With Npgsql 10, `NpgsqlTransaction.Save/Rollback/Release(name)` quote the savepoint name only when it needs quoting for
its characters (upper case, symbols). A name that is a reserved SQL word, such as `check` or `order`, is sent unquoted
and fails with 42601 at the next command. `MicroTransaction.CreateSavepointAsync`/`RollbackToSavepointAsync`/
`ReleaseSavepointAsync` pass the name to the driver, so document in PRD TX (savepoints) that savepoint names should be
plain identifiers that are not SQL keywords. EF Micro's own savepoint (`__EFMicroSavepoint`) is unaffected.

## G-2 (review round): collection-element registrations

**Behavior now.** `EfMicro.CollectionElements.g.cs` (value types queries project into collections, registered for
NativeAOT) names only element types generated code can name: no type parameter anywhere in the name (an element type
nested in a generic type, `Repo<T>.Row`, broke the build with CS0246), not file-local, accessible, and not
`[Obsolete(error: true)]` (CS0619 can't be suppressed). Such types are not registered; under NativeAOT, a query that
projects them into a collection fails at run time as before G-2 (the reflection-free path needs the registration). The
file now suppresses the `[Experimental]` / `[Obsolete(DiagnosticId = ...)]` IDs of the element types it names, like the
entity files (an experimental enum in a collection projection failed with `error APP900` in the generated file).

**Docs to change.** None beyond the G-2 notes of its owner; if the AOT docs list what is registered, add "element types
nested in generic types and obsolete-as-error types are not registered".
