#Requires -Version 5.1
# No Pester dependency. Checks that package-client-setup.ps1 never builds a setup ZIP that silently
# leaves out a requested Inventor year, or builds against API assemblies Autodesk did not sign (#22).
# The NuGet folder is synthetic, so results do not depend on this machine.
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
# Synthetic assemblies cannot carry a real signature: the file text names the signer, "Autodesk" being valid.
function Get-AuthenticodeSignature([string]$LiteralPath) {
    $signer = (Get-Content -LiteralPath $LiteralPath -Raw).Trim()
    if ($signer -eq 'unsigned') { return [pscustomobject]@{ Status = 'NotSigned'; SignerCertificate = $null } }
    if ($signer -eq 'tampered') { return [pscustomobject]@{ Status = 'HashMismatch'; SignerCertificate = [pscustomobject]@{ Subject = 'CN="Autodesk, Inc.", O="Autodesk, Inc.", C=US' } } }
    return [pscustomobject]@{ Status = 'Valid'; SignerCertificate = [pscustomobject]@{ Subject = "CN=`"$signer`", O=`"$signer`", C=US" } }
}
function New-PackagesRoot([int[]]$Years) {
    $root = Join-Path $testRoot ('nuget-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    foreach ($year in $Years) { foreach ($name in 'Inventor.Interop', 'iLogic.Automation', 'iLogic.Interfaces') { Set-ApiDll $root $year $name 'Autodesk, Inc.' } }
    return $root
}
function Get-ApiDllPath([string]$Root, [int]$Year, [string]$Name) {
    $id = if ($Name -eq 'Inventor.Interop') { 'interop' } else { $Name.ToLowerInvariant() }
    return "$Root\tylerwarner.inventor.api.$id\$Year.0.0\ref\net48\Autodesk.$Name.dll"
}
function Set-ApiDll([string]$Root, [int]$Year, [string]$Name, [string]$Signer) {
    $path = Get-ApiDllPath $Root $Year $Name
    New-Item -ItemType Directory -Path (Split-Path $path) -Force | Out-Null
    Set-Content -LiteralPath $path $Signer
}
function Get-ThrownMessage([scriptblock]$Body) {
    try { & $Body } catch { return $_.Exception.Message }
    throw 'Expected an error, none was thrown'
}
$allYears = @(2022, 2023, 2024, 2025, 2026, 2027)

try {
    Test 'Missing 2022-2024 API assemblies stop packaging and name those years (#22)' {
        $root = New-PackagesRoot @(2025, 2026, 2027)
        $msg = Get-ThrownMessage { Assert-InventorApi $allYears $root }
        Assert ($msg -like '*Inventor 2022, 2023, 2024 in *') "Missing years not named: $msg"
    }

    Test 'One missing assembly is enough to stop that year' {
        foreach ($name in 'Inventor.Interop', 'iLogic.Automation', 'iLogic.Interfaces') {
            $root = New-PackagesRoot $allYears
            Remove-Item -LiteralPath (Get-ApiDllPath $root 2023 $name)
            $msg = Get-ThrownMessage { Assert-InventorApi $allYears $root }
            Assert ($msg -like '*Inventor 2023 in *') "$name : $msg"
        }
    }

    Test 'Every requested year with Autodesk-signed assemblies passes' {
        Assert-InventorApi $allYears (New-PackagesRoot $allYears)
    }

    Test 'Assemblies not signed by Autodesk are refused and named' {
        foreach ($signer in 'unsigned', 'tampered', 'Somebody Else', 'Not Autodesk, Inc.') {
            $root = New-PackagesRoot $allYears
            Set-ApiDll $root 2024 'iLogic.Automation' $signer
            $msg = Get-ThrownMessage { Assert-InventorApi $allYears $root }
            Assert ($msg -like '*Autodesk.iLogic.Automation.dll (2024).') "$signer : $msg"
        }
    }

    Test '-Years limits the check to the requested years' {
        Assert-InventorApi @(2026) (New-PackagesRoot @(2026))
    }

    Test 'Script stops before publishing the server or writing a ZIP when the API packages cannot be restored' {
        $empty = Join-Path $testRoot ('feed-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $empty -Force | Out-Null
        $out = Join-Path $testRoot ('out-' + [guid]::NewGuid().ToString('N'))
        # A copy of the sources, so the repo's own obj folders keep their restore state.
        $repo = Join-Path $testRoot ('repo-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path "$repo\src\plugin-inv22" -Force | Out-Null
        $src = Join-Path $PSScriptRoot '../../src'
        Copy-Item "$src\InventorReferences.targets" "$repo\src"
        Copy-Item "$src\plugin-inv22\*.csproj" "$repo\src\plugin-inv22"
        $saved = $env:RestoreSources, $env:NUGET_PACKAGES
        $env:RestoreSources = $empty
        $env:NUGET_PACKAGES = Join-Path $empty 'packages'
        try {
            $msg = Get-ThrownMessage { & $packager -RepoRoot $repo -OutputDir $out -Version '0.0.0-test' -AllowDirty 3>$null 6>$null | Out-Null }
        } finally { $env:RestoreSources, $env:NUGET_PACKAGES = $saved }
        Assert ($msg -like 'Inventor 2022 add-in: NuGet restore failed*') "Unexpected error: $msg"
        $serverStage = Join-Path $out 'stage\server'
        Assert (-not (Get-ChildItem -LiteralPath $serverStage -Force)) 'Server was published'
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
