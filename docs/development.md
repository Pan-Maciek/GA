# Development

| Project | What |
|---|---|
| `GA` | Runtime: attributes, operators, engines |
| `GA.Generators` | Incremental source generator, shipped inside the GA package |
| `GA.Samples` | Console examples. The generated code lands in `obj/.../generated` |
| `GA.Playground` | Interactive desktop demos (Avalonia) |
| `GA.Tests` | Generator diagnostics, operators, engine determinism and correctness |
| `GA.Benchmarks` | Speed (BenchmarkDotNet) and solution quality at fixed evaluation budgets |

```sh
dotnet test
dotnet run -c Release --project GA.Benchmarks -- --filter '*'                      # all benchmarks
dotnet run -c Release --project GA.Benchmarks -- --filter '*OperatorBenchmarks*'   # one class
dotnet run -c Release --project GA.Benchmarks -- quality                           # solution quality of the defaults
```

The benchmarks use a BenchmarkDotNet 0.16 preview, because 0.15 doesn't recognise .NET 11.

## Ideas

- Per-item domains for `Span` genes (e.g. a different max count per item)
- User-written `[BatchFitness]` for SIMD/GPU evaluation of a whole chunk
- Merging adjacent genes with identical operators into a single call
