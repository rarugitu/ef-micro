using Rarugitu.EfMicro.AotSample;

// NativeAOT acceptance sample (ARCHITECTURE.md §9). Publish with PublishAot=true: the build treats every trim and AOT
// warning as an error. The sample is built for PostgreSQL by default, or for SQL Server with -p:SampleProvider=SqlServer.
// Set EFMICRO_PG_CONNECTION (PostgreSQL build) or EFMICRO_SQLSERVER_CONNECTION (SQL Server build) to a connection string
// for an existing database to exercise the database sections; they replace the `aot_sample` schema there. Without it
// only the model, expression-tree and SQL sections run. Exit code 0 = every section passed.
//
// Each feature is one section class in Sections/. To cover a feature that lands later, add a section and list it in
// SampleSections.All (and remove it from SampleSections.Pending).
var connectionString = Environment.GetEnvironmentVariable(SampleDatabase.ConnectionVariable) is { Length: > 0 } value ? value : null;
var runner = new SampleRunner(connectionString);
return await runner.RunAsync(SampleSections.All, SampleSections.Pending);
