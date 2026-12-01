using BenchmarkDotNet.Running;

// Run all:            dotnet run -c Release --project GA.Benchmarks -- --filter '*'
// One class:          dotnet run -c Release --project GA.Benchmarks -- --filter '*OperatorBenchmarks*'
// Quick smoke run:    dotnet run -c Release --project GA.Benchmarks -- --filter '*' --job dry
// With a profiler:    add --profiler EP (Windows ETW) or attach dotnet-trace; see BenchmarkDotNet docs.
BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
