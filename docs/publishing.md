# Build, install and publish

[Українська](uk/publishing.md) · [README](../README.md)

From the repository root, run the release checks with the SDK in `global.json`. Install the .NET 8, 9, 10 and 11 runtimes for the complete test matrix.

~~~sh
dotnet restore
dotnet format --verify-no-changes --no-restore
dotnet build -c Release
dotnet test -c Release
dotnet pack -c Release -o artifacts
bash scripts/check-readme.sh
bash scripts/check-package.sh artifacts
~~~

On Windows use `./scripts/check-readme.ps1` and `./scripts/check-package.ps1 artifacts` in PowerShell. The archives are `Sunmeat.Lens.1.0.0.nupkg`, `Sunmeat.Lens.Roslyn.1.0.0.nupkg`, `Sunmeat.Lens.Raster.1.0.0.nupkg`, and matching `.snupkg` symbol files. CI checks package metadata, all four frameworks, license and README assets, portable symbols, Source Link and an isolated consumer. For a local consumer, add the artifact directory as a NuGet source alongside nuget.org so third-party dependencies can resolve.

After approval, configure NuGet Trusted Publishing for all three package IDs, the `sunmeat/lens` repository, `publish.yml`, and the `nuget` environment. Set the repository variable `NUGET_USER` to the NuGet account. Run the manual workflow from `main` with confirmation `Sunmeat.Lens`. Inspect the package pages and rendered READMEs after indexing. [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)
