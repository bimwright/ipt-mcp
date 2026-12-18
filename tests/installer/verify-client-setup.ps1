#Requires -Version 5.1
<#
.SYNOPSIS
  Check a real Setup ZIP: an add-in for every Inventor year, built against that year's first release,
  and no Autodesk assembly inside (#22). Reads the ZIP in a temporary folder; installs nothing.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Zip, [int[]]$Years = @(2022, 2023, 2024, 2025, 2026, 2027))
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('ipt-setup-check-' + [guid]::NewGuid().ToString('N'))
try {
    Expand-Archive -LiteralPath $Zip -DestinationPath $root
    $manifest = Get-Content -LiteralPath (Join-Path $root 'manifest.json') -Raw | ConvertFrom-Json
    if (($manifest.packedYears -join ',') -ne ($Years -join ',')) { throw "manifest packedYears: $($manifest.packedYears -join ',')" }
    $package = [xml](Get-Content -LiteralPath (Join-Path $root 'bundle\PackageContents.xml') -Raw)
    foreach ($year in $Years) {
        $nn = $year - 2000
        $dir = Join-Path $root "bundle\Contents\$year"
        foreach ($file in "Bimwright.Ipt.Plugin.Inv$nn.dll", "Bimwright.Ipt.Inv$nn.addin") {
            if (-not (Test-Path -LiteralPath (Join-Path $dir $file) -PathType Leaf)) { throw "Inventor ${year}: $file is missing" }
        }
        $series = 'I' + ($year - 1996)
        if (-not @($package.ApplicationPackage.Components | Where-Object { $_.RuntimeRequirements.SeriesMin -eq $series -and $_.RuntimeRequirements.SeriesMax -eq $series }).Count) { throw "Inventor ${year}: no $series entry in PackageContents.xml" }
    }
    $autodesk = @(Get-ChildItem -LiteralPath $root -Recurse -File -Filter 'Autodesk.*')
    if ($autodesk.Count) { throw "Autodesk files must not ship: $($autodesk.Name -join ', ')" }
    Write-Host "OK: Inventor $($Years -join ', '), no Autodesk assembly"
} finally { if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force } }
