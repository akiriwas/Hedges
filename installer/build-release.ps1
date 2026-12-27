<#
.SYNOPSIS
    Builds NativeAOT Windows binaries, enforces the NFR-001 <= 25 MB size gate,
    packages the WiX v5 per-user MSI installer and Portable .zip, and writes SHA256SUMS.txt.
.EXAMPLE
    .\installer\build-release.ps1 -Version 0.3.0 -Rid win-x64
#>
param(
    [string]$Version = "",
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Rid = "win-x64",
    [switch]$SkipMsi
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$buildProps = Get-Content (Join-Path $RepoRoot "Directory.Build.props")
    $Version = $buildProps.Project.PropertyGroup.Version.Trim()
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Could not read <Version> from Directory.Build.props and -Version was not specified."
    }
}
$Version = $Version.TrimStart('v')
$Arch = if ($Rid -eq "win-arm64") { "arm64" } else { "x64" }
$MsBuildPlatform = if ($Rid -eq "win-arm64") { "ARM64" } else { "x64" }
$PublishDir = Join-Path $RepoRoot "artifacts\$Rid"
$DistDir = Join-Path $RepoRoot "artifacts\release"

New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null
New-Item -ItemType Directory -Force -Path $DistDir | Out-Null

Write-Host "==> Publishing hedges-host.exe ($Rid NativeAOT, v$Version)..." -ForegroundColor Cyan
dotnet publish (Join-Path $RepoRoot "src\Hedges.Host\Hedges.Host.csproj") `
    -c Release -r $Rid -p:Platform=$MsBuildPlatform -p:Version=$Version -o $PublishDir

Write-Host "==> Publishing hedges.exe ($Rid NativeAOT, v$Version)..." -ForegroundColor Cyan
dotnet publish (Join-Path $RepoRoot "src\Hedges.Cli\Hedges.Cli.csproj") `
    -c Release -r $Rid -p:Version=$Version -o $PublishDir

# Enforce NFR-001 <= 25 MB binary payload gate
$hostSize = (Get-Item (Join-Path $PublishDir "hedges-host.exe")).Length
$cliSize  = (Get-Item (Join-Path $PublishDir "hedges.exe")).Length
$wv2Path  = Join-Path $PublishDir "WebView2Loader.dll"
$wv2Size  = if (Test-Path $wv2Path) { (Get-Item $wv2Path).Length } else { 0 }
$totalBytes = $hostSize + $cliSize + $wv2Size
$totalMb = [math]::Round($totalBytes / 1MB, 2)

Write-Host "    hedges-host.exe   : $([math]::Round($hostSize / 1MB, 2)) MB"
Write-Host "    hedges.exe        : $([math]::Round($cliSize / 1MB, 2)) MB"
Write-Host "    WebView2Loader.dll: $([math]::Round($wv2Size / 1KB, 1)) KB"
Write-Host "    Combined ($Rid)   : $totalMb MB (NFR-001 Limit: 25 MB)" -ForegroundColor Green

if ($totalBytes -gt (25 * 1024 * 1024)) {
    throw "NFR-001 FAILED: Combined payload ($totalMb MB) exceeds 25 MB limit!"
}

# Build Portable .zip with .portable marker (zero registry writes, stores config in .\data\)
$PortableStage = Join-Path $RepoRoot "artifacts\portable-$Rid"
if (Test-Path $PortableStage) { Remove-Item -Recurse -Force $PortableStage }
New-Item -ItemType Directory -Force -Path $PortableStage | Out-Null

Copy-Item (Join-Path $PublishDir "hedges-host.exe") $PortableStage
Copy-Item (Join-Path $PublishDir "hedges.exe") $PortableStage
if (Test-Path $wv2Path) { Copy-Item $wv2Path $PortableStage }
Copy-Item (Join-Path $RepoRoot "LICENSE") $PortableStage
Set-Content -Path (Join-Path $PortableStage ".portable") -Value "Portable Mode marker: Hedges stores config, snapshots, and WebView2 cache in .\data\"

$PortableZip = Join-Path $DistDir "Hedges-$Version-$Rid-portable.zip"
if (Test-Path $PortableZip) { Remove-Item -Force $PortableZip }
Compress-Archive -Path (Join-Path $PortableStage "*") -DestinationPath $PortableZip -CompressionLevel Optimal
Write-Host "==> Built Portable ZIP: $PortableZip" -ForegroundColor Green

# Build WiX v5 Per-User MSI
if (-not $SkipMsi) {
    Write-Host "==> Building WiX v5 Per-User MSI ($Arch)..." -ForegroundColor Cyan
    $MsiOutDir = Join-Path $RepoRoot "artifacts\msi-$Arch"
    dotnet build (Join-Path $RepoRoot "installer\Hedges.Installer\Hedges.Installer.wixproj") `
        -c Release `
        -p:InstallerPlatform=$Arch `
        -p:PackageVersion=$Version `
        -p:PublishDir=$PublishDir `
        -o $MsiOutDir

    $BuiltMsi = Get-ChildItem -Path $MsiOutDir -Filter "*.msi" | Select-Object -First 1
    if ($null -eq $BuiltMsi) { throw "WiX build succeeded but no .msi was found in $MsiOutDir" }
    $FinalMsi = Join-Path $DistDir "Hedges-$Version-$Rid.msi"
    Copy-Item $BuiltMsi.FullName $FinalMsi -Force
    Write-Host "==> Built Per-User MSI: $FinalMsi" -ForegroundColor Green
}

# Generate SHA-256 checksums
$HashLines = Get-ChildItem -Path $DistDir -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" } | Sort-Object Name | ForEach-Object {
    $h = (Get-FileHash -Path $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $($_.Name)"
}
Set-Content -Path (Join-Path $DistDir "SHA256SUMS.txt") -Value $HashLines
Write-Host "==> Release artifacts ready in $DistDir" -ForegroundColor Cyan
