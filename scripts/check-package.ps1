param([string]$Artifacts = 'artifacts')
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$PackagePath = (Resolve-Path $Artifacts).Path
Push-Location $Root
try {
    dotnet run --project scripts/Lens.Verify -c Release -- package $Root $PackagePath
    if ($LASTEXITCODE -ne 0) { throw "NuGet verification failed." }
} finally { Pop-Location }
