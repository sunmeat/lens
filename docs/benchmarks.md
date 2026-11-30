# BenchmarkDotNet measurements

[Українська](uk/benchmarks.md) · [README](../README.md)

The suite measures CLR type inspection, object graphs, PE metadata, dependency graphs, SVG generation and Roslyn source analysis. Each workload uses a small fixture. Compare runs using the same workload, .NET runtime and hardware. The hosted workflow publishes the full reports and runner context. [Benchmark workflow](https://github.com/sunmeat/lens/actions/workflows/benchmarks.yml)

~~~sh
dotnet run -c Release --project benchmarks/Sunmeat.Lens.Benchmarks -- --filter '*LensBenchmarks*' --job short
~~~
