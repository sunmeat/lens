# Architecture and related tools

[Українська](uk/comparison.md) · [README](../README.md)

The core owns an immutable model shared by the reflection and metadata frontends. The optional Roslyn package projects symbols into that model. Graph construction is bounded. Strongly connected components use two iterative graph passes with linear traversal in nodes and edges after building sorted adjacency. Rendering uses inheritance ranks followed by bounded rows and orthogonal routes. Offline reports reuse the SVG renderer and emit literal client-side data.

| Tool | Reviewed focus | License |
| --- | --- | --- |
| NDepend | Commercial .NET architecture analysis, metrics and query rules | [Commercial licensing](https://www.ndepend.com/purchase) |
| ArchUnitNET | Typed architecture rules over .NET assemblies | [Apache-2.0](https://github.com/TNG/ArchUnitNET/blob/main/LICENSE) |
| NetArchTest | Rule assertions about .NET types and dependencies | [MIT](https://github.com/BenMorris/NetArchTest/blob/master/LICENSE) |
| Roslyn | C# compiler and semantic analysis | [MIT](https://github.com/dotnet/roslyn/blob/main/License.txt) |
| ILSpy | .NET decompilation and assembly browser | [MIT](https://github.com/icsharpcode/ILSpy/blob/master/LICENSE) |
| PlantUML | Text-based UML notation and rendering | [LGPL-3.0 repository default](https://github.com/plantuml/plantuml/blob/master/LICENSE) |
| Mermaid | Text-based diagrams and browser rendering | [MIT](https://github.com/mermaid-js/mermaid/blob/develop/LICENSE) |
| Graphviz | DOT input and graph layout | [EPL-2.0](https://graphviz.org/license/) |
| DocFX | .NET API documentation and static sites | [MIT](https://github.com/dotnet/docfx/blob/main/LICENSE) |
| Doxygen | Cross-language API documentation | [GPL-2.0](https://github.com/doxygen/doxygen/blob/master/LICENSE) |

Sunmeat.Lens exports diagram syntax and renders its own SVG. It has no external package dependencies. Sunmeat.Lens.Roslyn depends on the independently distributed Microsoft.CodeAnalysis.CSharp package. The test and benchmark tools ship separately.

Sunmeat.Lens.Raster uses the optional [Svg.Skia](https://www.nuget.org/packages/Svg.Skia/5.2.4) and [SkiaSharp](https://github.com/mono/SkiaSharp) MIT-licensed packages.
