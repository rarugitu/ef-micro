using BenchmarkDotNet.Running;

// Benchmarks against EF Core, Dapper and linq2db (PRD performance goals) come later.
// For now there is one in-memory benchmark of query compilation with a warm plan cache.
BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
