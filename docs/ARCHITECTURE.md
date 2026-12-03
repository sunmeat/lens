# Architecture

Sunmeat.Lens addresses reflection and Roslyn code analysis, UML, dependency reports and raster export. Source project boundaries: Sunmeat.Lens, Sunmeat.Lens.Roslyn, Sunmeat.Lens.Raster. Verification: Sunmeat.Lens.Tests. This is a project-level overview, not an audited dependency graph.

Keep public contracts stable and optional integrations separate from core behavior. Review type discovery, dependency graphs, malformed source and deterministic rendering when changing boundaries. See [README](../README.md) and [benchmarks](./benchmarks.md) · [compatibility](./compatibility.md) · [security](./security.md) · [roadmap](./roadmap.md) · [usage](./usage.md) · [blueprints](./blueprints.md) · [comparison](./comparison.md).
