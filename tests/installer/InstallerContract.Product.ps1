#Requires -Version 5.1
# ipt-mcp values and setup fixture for InstallerContract.Tests.ps1 (BW-INSTALL-001).
# Each gateway has its own copy of this file; the test file itself is shared.

$Product = @{
    Id               = 'ipt-mcp'
    HostProcess      = 'Inventor'
    ServerExe        = 'ipt-mcp.exe'
    PackedYears      = @(2025)
    NotPackedYear    = 2024
    ExtraManagedYear = 2026
    # Pre-rename data root under %LOCALAPPDATA%; $null when the product has none.
    LegacyRoot       = $null
    # Server executable name of releases before the rename; old copies may still run it.
    LegacyServerExe  = 'Bimwright.Ipt.Server.exe'
}

$productRepo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$productTokens = $null; $productErrors = $null
$productAst = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $productRepo 'scripts/install.ps1'), [ref]$productTokens, [ref]$productErrors)
$clientIdsFunction = $productAst.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-IptMcpClientIds' }, $true)
. ([scriptblock]::Create($clientIdsFunction.Extent.Text))

function Get-ProductBundleRoot { Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\Bimwright.Ipt.bundle' }

# Where the plug-in for one host year lands.
function Get-ProductPluginPath([int]$Year) { Join-Path (Get-ProductBundleRoot) "Contents\$Year" }

# An add-in manifest with the product's ClientId for that year.
function Write-ProductAddin([string]$Dir, [int]$Year) {
    $nn = '{0:00}' -f ($Year - 2000)
    $id = (Get-IptMcpClientIds)[$Year - 2022]
    New-Item -ItemType Directory -Path $Dir -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $Dir "Bimwright.Ipt.Inv$nn.addin"), "<?xml version=`"1.0`" encoding=`"utf-8`"?><Addin Type=`"Standard`"><ClassId>{$id}</ClassId><ClientId>{$id}</ClientId><DisplayName>fixture</DisplayName><Assembly>Bimwright.Ipt.Plugin.Inv$nn.dll</Assembly></Addin>")
    [IO.File]::WriteAllText((Join-Path $Dir "Bimwright.Ipt.Plugin.Inv$nn.dll"), "fixture plug-in $Year")
}

# A complete synthetic setup root: scripts from this repo, a fake add-in
# payload, the stub server and a manifest with every file's checksum.
function New-ProductSetup([string]$Root, [string]$ServerStub) {
    # Windows PowerShell finds LocalApplicationData under USERPROFILE. Without this folder it gets an empty path and
    # writes its module cache (Microsoft\Windows\PowerShell\) into the current folder, which is the repository.
    New-Item -ItemType Directory -Path "$env:USERPROFILE\AppData\Local" -Force | Out-Null
    New-Item -ItemType Directory -Path $Root -Force | Out-Null
    foreach ($name in 'install.ps1', 'install-contract.ps1', 'uninstall.ps1', 'uninstall-all.ps1') {
        Copy-Item -LiteralPath (Join-Path $productRepo "scripts/$name") -Destination (Join-Path $Root $name) -Force
    }
    $bundle = Join-Path $Root 'bundle'
    New-Item -ItemType Directory -Path $bundle -Force | Out-Null
    $components = foreach ($year in $Product.PackedYears) {
        Write-ProductAddin (Join-Path $bundle "Contents\$year") $year
        '<Components Description="Inventor {0}"><RuntimeRequirements OS="Win64" Platform="Inventor" SeriesMin="I{1}" SeriesMax="I{1}" /><ComponentEntry AppName="Bimwright Inventor MCP {0}" ModuleName="./Contents/{0}/Bimwright.Ipt.Inv{2:00}.addin" /></Components>' -f $year, ($year - 1996), ($year - 2000)
    }
    [IO.File]::WriteAllText((Join-Path $bundle 'PackageContents.xml'), ('<?xml version="1.0" encoding="utf-8"?><ApplicationPackage SchemaVersion="1.0" AutodeskProduct="Inventor" Name="Bimwright Inventor MCP" AppVersion="99.0.0" ProductType="Application"><RuntimeRequirements OS="Win64" Platform="Inventor" />' + ($components -join '') + '</ApplicationPackage>'))
    New-Item -ItemType Directory -Path (Join-Path $Root 'server') -Force | Out-Null
    Copy-Item -LiteralPath $ServerStub -Destination (Join-Path $Root 'server/ipt-mcp.exe') -Force
    Write-ProductManifest $Root
}

function Write-ProductManifest([string]$Root) {
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    $files = @(Get-ChildItem -LiteralPath $Root -Recurse -File | Where-Object { $_.Name -ne 'manifest.json' } | Sort-Object FullName | ForEach-Object {
        [ordered]@{ path = $_.FullName.Substring($prefix.Length).Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(); bytes = $_.Length }
    })
    $manifest = [ordered]@{ name = 'IptMcp.Setup'; version = '99.0.0'; commit = 'fixture'; dirty = $false; platform = 'win-x64'
        packedYears = @($Product.PackedYears); supportedYears = @($Product.PackedYears); packedInventorYears = @($Product.PackedYears)
        server = [ordered]@{ command = 'server/ipt-mcp.exe'; selfContained = $true; requiresDotnet = $false }; files = $files }
    [IO.File]::WriteAllText((Join-Path $Root 'manifest.json'), ($manifest | ConvertTo-Json -Depth 10))
}

# A plug-in for another year that an older release installed.
function Add-ProductManagedYear([int]$Year) { Write-ProductAddin (Get-ProductPluginPath $Year) $Year }

# A file inside the setup payload, to tamper with.
function Get-ProductPayloadFile([string]$Root) { Join-Path $Root ('bundle/Contents/{0}/Bimwright.Ipt.Plugin.Inv{1:00}.dll' -f $Product.PackedYears[0], ($Product.PackedYears[0] - 2000)) }
