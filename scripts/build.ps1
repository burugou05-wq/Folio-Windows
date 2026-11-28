param(
    [ValidateSet("x64", "ARM64")]
    [string]$Platform = "x64",
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$RunTests
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot

try {
    Write-Host "Building Folio.sln ($Configuration | $Platform)..."
    dotnet build Folio.sln -c $Configuration -p:Platform=$Platform
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }

    if ($RunTests) {
        Write-Host "Running Folio.Tests..."
        dotnet test tests\Folio.Tests\Folio.Tests.csproj -c $Configuration --verbosity normal
        if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
    }
}
finally {
    Pop-Location
}
