#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Builds MongoLinqPadDriver and packages it as an .lpx6 file for LINQPad 7/8.

.DESCRIPTION
    An .lpx6 file is simply a ZIP archive containing:
      - The driver DLL and all its dependencies
      - A header.xml manifest

    Run this script from the repo root.

.EXAMPLE
    .\build-scripts\Build-Lpx6.ps1
    .\build-scripts\Build-Lpx6.ps1 -InstallLocally   # also deploys to LINQPad drivers folder
#>

param(
    [switch]$InstallLocally,
    [string]$Configuration = "Release"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot   = Split-Path $PSScriptRoot -Parent
$SrcDir     = Join-Path $RepoRoot "Source/src/MongoLinqPadDriver"
$OutputDir  = Join-Path $RepoRoot "out"
$PublishDir = Join-Path $OutputDir "publish"
$LpxPath    = Join-Path $OutputDir "MongoLinqPadDriver.lpx6"

# ── 1. Clean ──────────────────────────────────────────────────────────────────
Write-Host "► Cleaning..." -ForegroundColor Cyan
if (Test-Path $OutputDir) { Remove-Item $OutputDir -Recurse -Force }
New-Item -ItemType Directory -Path $PublishDir | Out-Null

# ── 2. Publish (self-contained = false; LINQPad provides the runtime) ─────────
Write-Host "► Publishing $Configuration..." -ForegroundColor Cyan
dotnet publish "$SrcDir\MongoLinqPadDriver.csproj" `
    --configuration $Configuration `
    --runtime win-x64 `
    --no-self-contained `
    --output $PublishDir `
    -p:PublishSingleFile=false

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# ── 3. Write header.xml ───────────────────────────────────────────────────────
#
# LINQPad reads this to show the driver in the "Add Connection" dialog.
# The SupportedLINQPadVersions attribute tells LINQPad 7+ to accept the driver.
#
$headerXml = @"
<?xml version="1.0" encoding="utf-8" ?>
<DataContextDriver
    SupportedLINQPadVersions="7.0-999"
    IsPublic="true">

  <MainAssembly>MongoLinqPadDriver.dll</MainAssembly>
  <DriverClass>MongoLinqPadDriver.MongoDriver</DriverClass>

  <Name>MongoDB (Dynamic)</Name>
  <Description>
    Connects to MongoDB, samples documents to infer CLR types, and exposes
    strongly-typed IMongoQueryable&lt;T&gt; collections with full LINQPad
    schema-explorer support.  No model classes required.
  </Description>
  <Author>Jeremy Brown</Author>
  <Version>1.0.0</Version>
</DataContextDriver>
"@

$headerXml | Out-File -FilePath (Join-Path $PublishDir "header.xml") -Encoding utf8

# ── 4. Zip publish dir → .lpx6 ───────────────────────────────────────────────
Write-Host "► Creating $LpxPath..." -ForegroundColor Cyan
Compress-Archive -Path "$PublishDir\*" -DestinationPath $LpxPath -Force
Write-Host "   ✓ $(Split-Path $LpxPath -Leaf)  ($([math]::Round((Get-Item $LpxPath).Length/1KB))KB)" -ForegroundColor Green

# ── 5. Optionally install to local LINQPad drivers folder ─────────────────────
if ($InstallLocally)
{
    $DriversFolder = "$env:LOCALAPPDATA\LINQPad\Drivers\DataContext\NetCore\MongoLinqPadDriver"
    Write-Host "► Installing to $DriversFolder..." -ForegroundColor Cyan
    if (Test-Path $DriversFolder) { Remove-Item $DriversFolder -Recurse -Force }
    New-Item -ItemType Directory -Path $DriversFolder | Out-Null
    Copy-Item "$PublishDir\*" $DriversFolder -Recurse -Force
    Write-Host "   ✓ Installed.  Restart LINQPad to pick up changes." -ForegroundColor Green
}

Write-Host ""
Write-Host "Done!  To install manually:" -ForegroundColor White
Write-Host "  1. Open LINQPad → Add connection → View more drivers..." -ForegroundColor Gray
Write-Host "  2. Click 'Install driver from .LPX6 file...'" -ForegroundColor Gray
Write-Host "  3. Select: $LpxPath" -ForegroundColor Gray
