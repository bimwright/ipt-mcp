#Requires -Version 5.1
<#
.SYNOPSIS
  Build the end-user ipt-mcp setup ZIP. Builds every Inventor year in -Years against a real
  interop (no shape-only DLLs) and stops before packaging if any of them is missing or fails.
.PARAMETER Years
  Inventor years to package. Default: 2022-2027, which a release ZIP must contain. Pass only the
  years installed on this machine (for example -Years 2026) for a local build.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Config = 'Release',
    [string]$RepoRoot,
    [string]$Version,
    [string]$OutputDir,

    [ValidateNotNullOrEmpty()]
    [ValidateRange(2022, 2027)]
    [int[]]$Years = @(2022, 2023, 2024, 2025, 2026, 2027),

    # Package an uncommitted working tree for a throwaway test build.
    [switch]$AllowDirty
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not $RepoRoot) { $RepoRoot = Split-Path -Parent $PSScriptRoot }
$RepoRoot = (Resolve-Path $RepoRoot).Path

# A package must match a commit, otherwise testers exercise code nobody can
# identify. -AllowDirty marks the manifest instead.
$dirty = $false
$status = $null
try { $status = & git -C $RepoRoot status --porcelain 2>$null } catch { $status = $null } # no git: commit stays unknown, as below
if ($status) {
    if (-not $AllowDirty) { throw 'Working tree has uncommitted changes. Commit them so the package matches a commit, or pass -AllowDirty for a throwaway test package.' }
    $dirty = $true
    Write-Warning 'Packaging a dirty working tree (-AllowDirty): manifest records dirty=true.'
}
if (-not $OutputDir) { $OutputDir = Join-Path $RepoRoot 'build\client-setup' }

if (-not $Version) {
    $serverJsonPath = Join-Path $RepoRoot 'server.json'
    $Version = ((Get-Content -Raw -Path $serverJsonPath) | ConvertFrom-Json).version
}
if (-not $Version) { throw 'Pass -Version or set server.json version.' }

$displayVersion = if ($Version.StartsWith('v')) { $Version } else { "v$Version" }
$stageRoot = Join-Path $OutputDir 'stage'
$serverStage = Join-Path $stageRoot 'server'
$bundleStage = Join-Path $stageRoot 'bundle'
$contentsStage = Join-Path $bundleStage 'Contents'

if (Test-Path $stageRoot) { Remove-Item $stageRoot -Recurse -Force }
New-Item -ItemType Directory -Path $serverStage, $contentsStage -Force | Out-Null

function Find-InventorInteropDir([int]$year, [string]$ProgramFiles) {
    $candidates = @(
        "$ProgramFiles\Common Files\Autodesk Shared\Extensions $year\Framework\Interop",
        "$ProgramFiles\Common Files\Autodesk Shared\Inventor Interoperability $year\Bin",
        "$ProgramFiles\Autodesk\Inventor $year\Bin\Public Assemblies",
        "$ProgramFiles\Autodesk\Inventor $year\Bin"
    )
    foreach ($dir in $candidates) {
        if (Test-Path (Join-Path $dir 'Autodesk.Inventor.Interop.dll')) { return $dir }
    }
    return $null
}

# A setup ZIP never drops a requested year silently (#22): every year needs its
# interop before anything is built. Returns year -> interop folder.
function Resolve-InteropDirs([int[]]$Years, [string]$ProgramFiles) {
    $dirs = @{}
    $missing = @()
    foreach ($year in $Years) {
        $dir = Find-InventorInteropDir $year $ProgramFiles
        if ($dir) { $dirs[$year] = $dir } else { $missing += $year }
    }
    if ($missing.Count) {
        $found = @($Years | Where-Object { $dirs.ContainsKey($_) })
        $hint = if ($found.Count) { " For a local build, pass -Years $($found -join ',')." } else { '' }
        throw "No Autodesk.Inventor.Interop.dll for Inventor $($missing -join ', '). Install the interop for those years, or leave them out of -Years.$hint"
    }
    return $dirs
}

function TfmFor([int]$year) {
    if ($year -le 2024) { return 'net48' }
    if ($year -le 2026) { return 'net8.0-windows7.0' }
    return 'net10.0-windows7.0'
}

$Years = @($Years | Sort-Object -Unique)
# ProgramW6432 is the 64-bit Program Files folder, also from a 32-bit shell.
$programFiles = if ($env:ProgramW6432) { $env:ProgramW6432 } else { 'C:\Program Files' }
$interopDirs = Resolve-InteropDirs $Years $programFiles

Write-Host "=== ipt-mcp package-client-setup ($displayVersion) ==="

$serverProject = Join-Path $RepoRoot 'src\server\Bimwright.Ipt.Server.csproj'
& dotnet publish $serverProject -c $Config -r win-x64 --self-contained true /p:PublishSingleFile=true -o $serverStage
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $LASTEXITCODE" }

$published = Join-Path $serverStage 'Bimwright.Ipt.Server.exe'
$friendly = Join-Path $serverStage 'ipt-mcp.exe'
if (-not (Test-Path $published)) { throw "Missing $published" }
Move-Item $published $friendly -Force

$packed = @()
foreach ($year in $Years) {
    $nn = '{0:00}' -f ($year - 2000)
    $interopDir = $interopDirs[$year]
    $csproj = Join-Path $RepoRoot "src\plugin-inv$nn\Bimwright.Ipt.Plugin.Inv$nn.csproj"
    $addin = Join-Path $RepoRoot "src\plugin-inv$nn\Bimwright.Ipt.Inv$nn.addin"
    Write-Host "[plugin] Inventor $year ($interopDir)"
    & dotnet build $csproj -c $Config --nologo -v q /p:InventorInteropDir="$interopDir"
    if ($LASTEXITCODE -ne 0) { throw "Inventor $year add-in build failed: $LASTEXITCODE" }
    $tfm = TfmFor $year
    $outDir = Join-Path $RepoRoot "src\plugin-inv$nn\bin\$Config\$tfm"
    $asm = "Bimwright.Ipt.Plugin.Inv$nn"
    $dll = Join-Path $outDir "$asm.dll"
    if (-not (Test-Path $dll)) { throw "Built but missing $dll" }
    $dest = Join-Path $contentsStage "$year"
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    Get-ChildItem $outDir -Filter '*.dll' | Where-Object { $_.Name -ne 'Autodesk.Inventor.Interop.dll' } |
        Copy-Item -Destination $dest -Force
    foreach ($extra in @("$asm.deps.json", "$asm.runtimeconfig.json")) {
        $p = Join-Path $outDir $extra
        if (Test-Path $p) { Copy-Item $p $dest -Force }
    }
    Copy-Item $addin (Join-Path $dest "Bimwright.Ipt.Inv$nn.addin") -Force
    $packed += [pscustomobject]@{ Year = $year; Addin = "Bimwright.Ipt.Inv$nn.addin" }
}

$nl = [Environment]::NewLine
$sb = [System.Text.StringBuilder]::new()
[void]$sb.Append('<?xml version="1.0" encoding="utf-8"?>' + $nl)
[void]$sb.Append('<ApplicationPackage SchemaVersion="1.0" AutodeskProduct="Inventor" Name="Bimwright Inventor MCP"' + $nl)
[void]$sb.Append("                    Description=`"Bimwright MCP gateway add-ins for Autodesk Inventor`"" + $nl)
[void]$sb.Append("                    AppVersion=`"$Version`" ProductType=`"Application`" ProductCode=`"{B1MW0001-0000-0000-0000-000000000001}`">" + $nl)
[void]$sb.Append('  <CompanyDetails Name="Bimwright" Url="https://github.com/bimwright/ipt-mcp" />' + $nl)
[void]$sb.Append('  <RuntimeRequirements OS="Win64" Platform="Inventor" />' + $nl)
foreach ($e in ($packed | Sort-Object Year)) {
    $series = 'I' + ($e.Year - 1996)
    [void]$sb.Append(('  <Components Description="Inventor {0}">' -f $e.Year) + $nl)
    [void]$sb.Append(('    <RuntimeRequirements OS="Win64" Platform="Inventor" SeriesMin="{0}" SeriesMax="{0}" />' -f $series) + $nl)
    [void]$sb.Append(('    <ComponentEntry AppName="Bimwright Inventor MCP {0}" ModuleName="./Contents/{0}/{1}" />' -f $e.Year, $e.Addin) + $nl)
    [void]$sb.Append('  </Components>' + $nl)
}
[void]$sb.Append('</ApplicationPackage>' + $nl)
Set-Content -Path (Join-Path $bundleStage 'PackageContents.xml') -Value $sb.ToString() -Encoding UTF8

Copy-Item (Join-Path $RepoRoot 'scripts\install.ps1') (Join-Path $stageRoot 'install.ps1') -Force
# Shared installer contract helpers (BW-INSTALL-001): result file and exit codes.
Copy-Item (Join-Path $RepoRoot 'scripts\install-contract.ps1') (Join-Path $stageRoot 'install-contract.ps1') -Force
# The shipped uninstaller is the full sweep (keeps personal data unless -Purge);
# uninstall.ps1 passes its arguments to uninstall-all.ps1.
Copy-Item (Join-Path $RepoRoot 'scripts\uninstall.ps1') (Join-Path $stageRoot 'uninstall.ps1') -Force
Copy-Item (Join-Path $RepoRoot 'scripts\uninstall-all.ps1') (Join-Path $stageRoot 'uninstall-all.ps1') -Force
# Agent install guide / docs are shipped when present so client wiring is documented offline.
foreach ($doc in 'AGENTS.md', 'README.md') {
    $docPath = Join-Path $RepoRoot $doc
    if (Test-Path -LiteralPath $docPath -PathType Leaf) { Copy-Item $docPath (Join-Path $stageRoot $doc) -Force }
}

function Get-Rel([string]$Root, [string]$Path) {
    return $Path.Substring($Root.Length).TrimStart('\', '/') -replace '\\', '/'
}
function Get-Sha256Lower([string]$Path) {
    return ((Get-FileHash -Algorithm SHA256 -Path $Path).Hash).ToLowerInvariant()
}

$commit = ''
try { $commit = (& git -C $RepoRoot rev-parse HEAD).Trim() } catch { }

$files = @()
foreach ($f in @(Get-ChildItem $stageRoot -File -Recurse | Sort-Object FullName)) {
    $files += [ordered]@{ path = Get-Rel $stageRoot $f.FullName; sha256 = Get-Sha256Lower $f.FullName; bytes = $f.Length }
}

$years = @($packed | ForEach-Object { $_.Year })
$manifest = [ordered]@{
    name = 'IptMcp.Setup'
    version = $Version
    generatedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    commit = $commit
    dirty = $dirty
    platform = 'win-x64'
    packedYears = $years
    supportedYears = $years
    packedInventorYears = $years
    supportedInventorYears = @(2022, 2023, 2024, 2025, 2026, 2027)
    server = [ordered]@{ command = 'server/ipt-mcp.exe'; selfContained = $true; requiresDotnet = $false }
    files = $files
}
$manifest | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $stageRoot 'manifest.json') -Encoding UTF8

$setupZip = Join-Path $OutputDir ("IptMcp.Setup-{0}-win-x64.zip" -f $displayVersion)
if (Test-Path $setupZip) { Remove-Item $setupZip -Force }
Compress-Archive -Path (Join-Path $stageRoot '*') -DestinationPath $setupZip -Force
$checksum = "$(Get-Sha256Lower $setupZip)  $([IO.Path]::GetFileName($setupZip))"
[IO.File]::WriteAllText("$setupZip.sha256", $checksum + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
Write-Host "Output : $setupZip"
Write-Host "Years  : $($years -join ', ')"
