param(
    [string]$Version = "1.0.0",
    [string[]]$Architectures = @("x64", "arm64"),
    [switch]$IncludeBundledOAuthFromEnv
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistRoot = Join-Path $RepoRoot "dist"
New-Item -ItemType Directory -Force -Path $DistRoot | Out-Null

# Support both PowerShell array syntax and comma-separated -File argument (e.g. "x64,arm64")
$ArchList = @($Architectures | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

$Checksums = @()

Push-Location $RepoRoot
try {
    foreach ($arch in $ArchList) {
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
    $isccCmd = Get-Command iscc -ErrorAction SilentlyContinue
    $isccPath = if ($isccCmd) { $isccCmd.Source } else {
        @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
        ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if ($isccPath) {
        Write-Host "Building Inno Setup x64 installer ($isccPath)..."
        & $isccPath "/DMyAppVersion=$Version" (Join-Path $PSScriptRoot "installer.iss")
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup build failed." }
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
