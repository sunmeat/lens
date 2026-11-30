# Compatibility

[Українська](uk/compatibility.md) · [README](../README.md)

All three packages target .NET 8, 9, 10 and 11. Build the repository with the .NET SDK pinned in `global.json`. CI builds, tests and installs packages on Linux, Windows and macOS. [CI matrix](https://github.com/sunmeat/lens/actions/workflows/ci.yml)

The core uses platform Reflection, System.Reflection.Metadata and System.Text.Json. The optional frontend uses Microsoft.CodeAnalysis.CSharp 5.12. The source compiler runs with that package's latest stable language mode and the host .NET platform references. Workload-specific projects can require compiler references or build inputs beyond the safe source scan. PE inspection can read supported managed DLL and EXE metadata from a different target framework without starting that framework. Native AOT and trimming verification are planned.

Offline HTML uses current browser support for SVG and basic JavaScript. Class SVG uses system fonts and standard SVG geometry.
