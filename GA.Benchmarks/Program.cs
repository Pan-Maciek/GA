using BenchmarkDotNet.Running;

// Run all:            dotnet run -c Release --project GA.Benchmarks -- --filter '*'
// One class:          dotnet run -c Release --project GA.Benchmarks -- --filter '*OperatorBenchmarks*'
// Quick smoke run:    dotnet run -c Release --project GA.Benchmarks -- --filter '*' --job dry
// With a profiler:    add --profiler EP (Windows ETW) or attach dotnet-trace; see BenchmarkDotNet docs.
// CPU profiling:      see ProfileHarness.cs
// Solution quality:   see QualityHarness.cs
if (args is ["profile", ..])
{
    GA.Benchmarks.ProfileHarness.Run(args.AsSpan(1));
    return;
}
if (args is ["quality", ..])
{
    GA.Benchmarks.QualityHarness.Run(args[1..]);
    return;
}
BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
