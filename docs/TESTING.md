# Testing

Test projects: Sunmeat.Lens.Tests. Run `dotnet test -c Release` from the solution root. Review [CI](../.github/workflows/ci.yml) for the actual matrix. Regression priorities: type discovery, dependency graphs, malformed source and deterministic rendering. Use deterministic fixtures, isolated temporary resources and sanitized data. Record environment, commands and failures; keep performance tests separate in `Sunmeat.Lens.Benchmarks`.
