using Rarugitu.EfMicro.AotSample;

// NativeAOT acceptance sample (ARCHITECTURE.md §9). Publish with PublishAot=true: the build treats every trim and AOT
// warning as an error. Run it with EFMICRO_PG_CONNECTION set to a PostgreSQL connection string to exercise the database
// sections; without it only the model, expression-tree and SQL sections run. Exit code 0 = every section passed.
//
// Each feature is one section class in Sections/. To cover a feature that lands later, add a section and list it in
// SampleSections.All (and remove it from SampleSections.Pending).
var connectionString = Environment.GetEnvironmentVariable("EFMICRO_PG_CONNECTION");
var runner = new SampleRunner(connectionString);
return await runner.RunAsync(SampleSections.All, SampleSections.Pending);
