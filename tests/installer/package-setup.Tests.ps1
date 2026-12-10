#Requires -Version 5.1
# No Pester dependency. Checks that package-client-setup.ps1 never builds a setup
# ZIP that silently leaves out a requested Inventor year (#22). Interop folders are
# synthetic files under a temporary Program Files root, so results do not depend
# on which Inventor versions this machine has.
[CmdletBinding()]
param([string]$ResultPath, [string]$TestRootParent = [IO.Path]::GetTempPath())
$ErrorActionPreference = 'Stop'
$testRoot = Join-Path $TestRootParent ('ipt-package-tests-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
$packager = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/package-client-setup.ps1')).Path
$tokens = $null; $parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($packager, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
# Dot-source only function definitions; the script body publishes and builds.
foreach ($fn in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)) {
    . ([scriptblock]::Create($fn.Extent.Text))
}
$results = New-Object System.Collections.Generic.List[object]
function Assert($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Test([string]$Name, [scriptblock]$Body) {
    try { & $Body; $results.Add([pscustomobject]@{name=$Name;passed=$true}); Write-Host "PASS $Name" }
    catch { $results.Add([pscustomobject]@{name=$Name;passed=$false;error=$_.Exception.Message}); Write-Host "FAIL $Name : $_" }
}
function New-ProgramFiles {
    $root = Join-Path $testRoot ('pf-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    return $root
}
# Layout: Extensions | Interoperability | PublicAssemblies | Bin, the folders the packager probes.
function Add-Interop([string]$ProgramFiles, [int]$Year, [string]$Layout) {
    $dir = switch ($Layout) {
        'Extensions'       { "$ProgramFiles\Common Files\Autodesk Shared\Extensions $Year\Framework\Interop" }
        'Interoperability' { "$ProgramFiles\Common Files\Autodesk Shared\Inventor Interoperability $Year\Bin" }
        'PublicAssemblies' { "$ProgramFiles\Autodesk\Inventor $Year\Bin\Public Assemblies" }
        'Bin'              { "$ProgramFiles\Autodesk\Inventor $Year\Bin" }
    }
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $dir 'Autodesk.Inventor.Interop.dll') 'synthetic'
    return $dir
}
function Get-ThrownMessage([scriptblock]$Body) {
    try { & $Body } catch { return $_.Exception.Message }
    throw 'Expected an error, none was thrown'
}
$allYears = @(2022, 2023, 2024, 2025, 2026, 2027)

try {
    Test 'Missing 2022-2024 interop stops packaging and names those years (#22)' {
        $pf = New-ProgramFiles
        Add-Interop $pf 2025 'Interoperability' | Out-Null
        Add-Interop $pf 2026 'Extensions' | Out-Null
        Add-Interop $pf 2027 'Bin' | Out-Null
        $msg = Get-ThrownMessage { Resolve-InteropDirs $allYears $pf }
        Assert ($msg -like '*Inventor 2022, 2023, 2024.*') "Missing years not named: $msg"
        Assert ($msg -like '*pass -Years 2025,2026,2027.*') "Local-build hint missing: $msg"
    }

    Test 'Every requested year with an interop resolves to its own folder' {
        $pf = New-ProgramFiles
        $expected = @{
            2022 = Add-Interop $pf 2022 'Extensions'
            2023 = Add-Interop $pf 2023 'Interoperability'
            2024 = Add-Interop $pf 2024 'PublicAssemblies'
            2025 = Add-Interop $pf 2025 'Bin'
            2026 = Add-Interop $pf 2026 'Extensions'
            2027 = Add-Interop $pf 2027 'Bin'
        }
        $dirs = Resolve-InteropDirs $allYears $pf
        Assert ($dirs.Count -eq 6) "Expected 6 years, got $($dirs.Count)"
        foreach ($year in $allYears) { Assert ($dirs[$year] -eq $expected[$year]) "Inventor $year resolved to $($dirs[$year])" }
    }

    Test 'Extensions interop wins over the Inventor Bin folder' {
        $pf = New-ProgramFiles
        $extensions = Add-Interop $pf 2027 'Extensions'
        Add-Interop $pf 2027 'Bin' | Out-Null
        $dirs = Resolve-InteropDirs @(2027) $pf
        Assert ($dirs[2027] -eq $extensions) "Resolved $($dirs[2027])"
    }

    Test '-Years limits the interop check to the requested years' {
        $pf = New-ProgramFiles
        $dir = Add-Interop $pf 2026 'Extensions'
        $dirs = Resolve-InteropDirs @(2026) $pf
        Assert ($dirs.Count -eq 1 -and $dirs[2026] -eq $dir) 'Only 2026 should resolve'
    }

    Test 'No interop for any requested year gives no -Years hint' {
        $pf = New-ProgramFiles
        $msg = Get-ThrownMessage { Resolve-InteropDirs @(2024, 2025) $pf }
        Assert ($msg -like '*Inventor 2024, 2025.*') "Missing years not named: $msg"
        Assert ($msg -notlike '*pass -Years*') "Unexpected hint: $msg"
    }

    Test 'Script stops before publishing the server or writing a ZIP when a year has no interop' {
        $pf = New-ProgramFiles
        Add-Interop $pf 2027 'Extensions' | Out-Null
        $out = Join-Path $testRoot ('out-' + [guid]::NewGuid().ToString('N'))
        $savedProgramFiles = $env:ProgramW6432
        $env:ProgramW6432 = $pf
        try {
            $msg = Get-ThrownMessage { & $packager -OutputDir $out -Version '0.0.0-test' -AllowDirty 3>$null 6>$null }
        } finally { $env:ProgramW6432 = $savedProgramFiles }
        Assert ($msg -like '*Inventor 2022, 2023, 2024, 2025, 2026.*') "Missing years not named: $msg"
        $serverStage = Join-Path $out 'stage\server'
        Assert (-not (Test-Path -LiteralPath $serverStage) -or -not (Get-ChildItem -LiteralPath $serverStage -Force)) 'Server was published'
        Assert (-not (Get-ChildItem -LiteralPath $out -Filter '*.zip' -ErrorAction SilentlyContinue)) 'A ZIP was written'
    }

    Test 'Years outside 2022-2027 or an empty list are rejected before the script runs' {
        foreach ($bad in @(@(2021), @(2028), @(2026, 2030), @())) {
            $out = Join-Path $testRoot ('out-' + [guid]::NewGuid().ToString('N'))
            $errorId = $null
            try { & $packager -Years $bad -OutputDir $out -Version '0.0.0-test' -AllowDirty 3>$null 6>$null } catch { $errorId = $_.FullyQualifiedErrorId }
            Assert ($errorId -like 'ParameterArgumentValidationError,*') "Years '$($bad -join ',')' not rejected by parameter validation: $errorId"
            Assert (-not (Test-Path -LiteralPath $out)) "Script body ran for Years '$($bad -join ',')'"
        }
    }
} finally {
    $report = [ordered]@{powershell=$PSVersionTable.PSVersion.ToString();packagerSha256=(Get-FileHash $packager -Algorithm SHA256).Hash;results=@($results.ToArray())}
    if ($ResultPath) { $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $ResultPath -Encoding UTF8 }
    # Only remove the uniquely created test directory under the resolved temp root.
    $resolved = [IO.Path]::GetFullPath($testRoot)
    $tempRoot = [IO.Path]::GetFullPath($TestRootParent).TrimEnd('\') + '\'
    if (-not $resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test cleanup path' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
if (@($results | Where-Object { -not $_.passed }).Count) { throw 'Package script regression tests failed' }
