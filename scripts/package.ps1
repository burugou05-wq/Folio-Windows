param(
    [string]$Version = "1.0.0",
    [string[]]$Architectures = @("x64", "arm64"),
    [switch]$IncludeBundledOAuthFromEnv
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistRoot = Join-Path $RepoRoot "dist"
New-Item -ItemType Directory -Force -Path $DistRoot | Out-Null

$Checksums = @()

Push-Location $RepoRoot
try {
    foreach ($arch in $Architectures) {
        $rid = "win-$arch"
        $platform = if ($arch -eq "arm64") { "ARM64" } else { "x64" }
        $publishDir = Join-Path $DistRoot "Folio-$rid"
        $zipName = "Folio-v$Version-$rid.zip"
        $zipPath = Join-Path $DistRoot $zipName

        if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
        if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

        Write-Host "Publishing $rid..."
        dotnet publish src\Folio.Windows\Folio.Windows.csproj `
            -c Release `
            -p:Platform=$platform `
            -r $rid `
            --self-contained true `
            -o $publishDir
        if ($LASTEXITCODE -ne 0) { throw "Publish failed for $rid" }

        if ($IncludeBundledOAuthFromEnv -and $env:FOLIO_GOOGLE_CLIENT_ID) {
            $secretVal = if ($env:FOLIO_GOOGLE_CLIENT_SECRET) { $env:FOLIO_GOOGLE_CLIENT_SECRET.Trim() } else { "" }
            $oauthJson = @{
                clientId = $env:FOLIO_GOOGLE_CLIENT_ID.Trim()
                clientSecret = $secretVal
                autoSyncEnabled = $true
            } | ConvertTo-Json
            Set-Content -Path (Join-Path $publishDir "oauth-defaults.json") -Value $oauthJson -Encoding UTF8
        }

        Write-Host "Creating $zipName..."
        Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
        $hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        $Checksums += "$hash  $zipName"
        Write-Host "  SHA256: $hash"
    }

    # Build Inno Setup installer if iscc.exe is installed
    $iscc = Get-Command iscc -ErrorAction SilentlyContinue
    if ($iscc) {
        Write-Host "Building Inno Setup x64 installer..."
        & $iscc.Source "/DMyAppVersion=$Version" (Join-Path $PSScriptRoot "installer.iss")
        $setupName = "Folio-v$Version-win-x64-setup.exe"
        $setupPath = Join-Path $DistRoot $setupName
        if (Test-Path $setupPath) {
            $setupHash = (Get-FileHash -Path $setupPath -Algorithm SHA256).Hash.ToLowerInvariant()
            $Checksums += "$setupHash  $setupName"
        }
    }
    else {
        Write-Host "Note: Inno Setup (iscc) not found; skipping .exe installer generation (ZIP packages generated)."
    }

    $sumsPath = Join-Path $DistRoot "SHA256SUMS.txt"
    Set-Content -Path $sumsPath -Value ($Checksums -join "`n") -Encoding UTF8
    Write-Host "Wrote $sumsPath"
}
finally {
    Pop-Location
}
