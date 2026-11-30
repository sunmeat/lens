# Inspection and analysis

[Українська](uk/usage.md) · [README](../README.md)

| Frontend | Entry point | Evidence |
| --- | --- | --- |
| Runtime types | `Lens.Inspect<T>()`, `Lens.InAssembly(assembly).Public().Find()` | Loaded CLR declarations, accessor visibility, constraints, attributes and nullable indicators |
| Object graph | `Lens.Inspect(value)` | Observed instance fields, supported collections and reference identity |
| Managed PE | `Lens.AnalyzeAssembly(path)` | Manifest, exported and internal type definitions, signatures, constants, attribute metadata and method RVAs |
| Source | `LensSource.AnalyzeSource`, `AnalyzeFile`, `AnalyzeDirectory`, `AnalyzeProject`, `AnalyzeSolution` | C# compiler symbols, source locations, diagnostics, resolved invocations and metrics |

Runtime discovery accepts filters by namespace, ancestry, interface, attribute, visibility and name. A selector such as `Lens.GetMemberPath<Order>(x => x.Customer.Name)` reads an expression tree. The reflection record indicator recognizes the C# reference-record clone convention. Source inspection reads record and record struct symbols directly. CLR metadata can describe pointers, function pointers and CLR generic constraints. Full source spelling and C#-specific semantics depend on the frontend.

Object graphs give the first observation of a reference an identity and use that identity for later references. Default structural inspection includes sampled arrays, exact standard list, dictionary and hash-set types. `LensOptions.ReadPropertyValues` and `EnumerateSequences` are explicit opt-ins. `LensIgnoreAttribute` and `LensSensitiveAttribute` apply to fields and properties. [Input and privacy boundaries](security.md)

## Source and architecture

The optional frontend uses Microsoft.CodeAnalysis.CSharp 5.12 with its latest stable language setting. It recognizes file-scoped namespaces, records, primary constructors, collection expressions, nullable references, generics and other syntax understood by that compiler. Source projects use the host .NET platform references, explicit constants, simple compile globs and optional common implicit usings. Local references between projects listed in a solution bind through Roslyn compilation references. Project analysis records target framework declarations and package names. Compiler results can differ from an evaluated build with imported properties, packages, generators, alternate target conditions or workloads. It returns reported diagnostics with partial models.

Use `DependencyGraph().Cycles()` for strongly connected components among modeled types. The graph distinguishes base types, interface realizations, nesting, associations, signature dependencies and resolved calls. Associations express observed type references, with ownership left to the application. `LensRules` checks namespace boundaries and cycles, offers contract-size and namespace-coupling review, and accepts caller-supplied `ILensAnalyzer` instances. Strategy and Factory Method candidates contain structural evidence for manual review.

Metrics include physical lines, distinct token-bearing lines, comment lines and cyclomatic estimates for methods, accessors and local functions. Decision counts include branching, loops, catch clauses, switch cases and arms, short-circuit logical operators, conditional access and coalescing. Nested local functions and lambdas are excluded from the host method count. The measures describe the inspected syntax.

## Diagrams and exports

Use `ToClassDiagram()`, `ToNamespaceDiagram()`, `ToComponentDiagram(mapping)` and `ToObjectDiagram()`. SVG supports color palettes, type stereotypes, inheritance ranks, member rows and relationship arrowheads. The layout bounds visible nodes and edges. Dense graphs can share routing lanes. A hollow triangle denotes inheritance or interface realization and dashed lines distinguish realization and dependencies. Nesting and association evidence remain available as edge metadata.

`Save(path)` chooses SVG, PlantUML, Mermaid, DOT, JSON, Markdown, HTML, GraphML or DGML by extension. Class exports in PlantUML and Mermaid contain member rows. Mermaid uses a flowchart for grouped and object diagrams. DOT, DGML and GraphML describe node and edge structure. Export formats can differ in the available notation and layout.

`SaveHtml` writes a standalone explorer with bounded graphs, search, namespace filters, details, keyboard selection, zoom and a theme switch. `SaveMarkdown` writes an API-oriented type reference. `SaveJson` and `LensModel.LoadJson` persist schema 1 snapshots for offline regeneration. Snapshots preserve symbol identities, diagnostic evidence, source locations and signatures.

## Public API and education

`PublicApi()` includes public types and accessible protected declarations. `Compare` distinguishes removed or structurally changed declarations, additions, and changes to defaults, constants, nullable details or consumer attributes that need review. SemVer guidance is advisory. Use the same analysis mode and library assembly name for comparable snapshots.

`LensCurriculum` accepts `LensRequirement` values or a JSON array such as `[{"feature":"interfaces","minimum":2},{"feature":"execution"}]`. Structural criteria include interfaces, abstract classes, inheritance, overrides, delegates, generics, events, properties, indexers and operators. Source criteria count observed collection constructions, resolved LINQ and System.Text.Json calls, and try/catch. A configured execution criterion requires a separate test. Possible patterns require manual review. The rubric reports evidence without assigning a grade.
