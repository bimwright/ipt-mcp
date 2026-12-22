#Requires -Version 5.1
# No Pester dependency. Execute production functions against isolated temporary files.
# Profile env vars (USERPROFILE, APPDATA, LOCALAPPDATA) are redirected to a
# sandbox under the test root for the whole run, so a function that ignores its
# fixture path cannot reach real user data.
[CmdletBinding()]
param([string]$ResultPath, [string]$TestRootParent = [IO.Path]::GetTempPath())
$ErrorActionPreference = 'Stop'
$testRoot = Join-Path $TestRootParent ('ipt-uninstaller-tests-' + [guid]::NewGuid().ToString('N'))
$sandboxUserProfile = Join-Path $testRoot 'profile\userprofile'
$sandboxAppData = Join-Path $testRoot 'profile\appdata'
$sandboxLocalAppData = Join-Path $testRoot 'profile\localappdata'
# Windows PowerShell finds LocalApplicationData under USERPROFILE. Without this folder it gets an empty path and
# writes its module cache (Microsoft\Windows\PowerShell\) into the current folder, which is the repository.
New-Item -ItemType Directory -Path "$sandboxUserProfile\AppData\Local", $sandboxAppData, $sandboxLocalAppData -Force | Out-Null
$savedUserProfile = $env:USERPROFILE
$savedAppData = $env:APPDATA
$savedLocalAppData = $env:LOCALAPPDATA
$env:USERPROFILE = $sandboxUserProfile
$env:APPDATA = $sandboxAppData
$env:LOCALAPPDATA = $sandboxLocalAppData
if ($env:USERPROFILE -ne $sandboxUserProfile -or $env:APPDATA -ne $sandboxAppData -or $env:LOCALAPPDATA -ne $sandboxLocalAppData) {
    throw 'Profile env redirection failed'
}
$uninstaller = Join-Path $PSScriptRoot '../../scripts/uninstall-all.ps1'
$tokens = $null; $parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile(
    (Resolve-Path $uninstaller), [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
# Dot-source only function definitions; the script body prompts and calls exit.
foreach ($fn in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)) {
    . ([scriptblock]::Create($fn.Extent.Text))
}
# Step4 must take the fixture root explicitly; without it the function falls
# back to the real profile and the tests would delete user data.
if (-not (Get-Command Invoke-Step4-Discovery).Parameters.ContainsKey('Root')) {
    throw 'Invoke-Step4-Discovery does not accept -Root; refusing to run'
}
$results = New-Object System.Collections.Generic.List[object]
$script:handled = @()
$script:skipped = @()
$script:failed  = @()
function Assert($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
# Stub server (IC-HST-03): with --sleep it keeps running and holds its own exe
# open like the .NET single-file host of ipt-mcp.exe.
$stubExe = Join-Path $testRoot 'stub-server.exe'
$stubSource = Join-Path $testRoot 'stub-server.cs'
[IO.File]::WriteAllText($stubSource, 'class P { static int Main(string[] a) { if (a.Length > 0 && a[0] == "--sleep") { using (new System.IO.FileStream(System.Reflection.Assembly.GetEntryAssembly().Location, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read | System.IO.FileShare.Delete)) System.Threading.Thread.Sleep(120000); } return 0; } }')
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /target:exe "/out:$stubExe" $stubSource | Out-Null
if (-not (Test-Path -LiteralPath $stubExe)) { throw 'Could not build the stub server' }
$script:stubs = New-Object System.Collections.Generic.List[object]
# Runs the stub as ipt-mcp.exe in $Dir with $Dir as its working directory, the
# way Claude Desktop starts the server.
function Start-ServerStub([string]$Dir) {
    $exe = Join-Path $Dir 'ipt-mcp.exe'
    Copy-Item -LiteralPath $stubExe -Destination $exe -Force
    $proc = Start-Process -FilePath $exe -ArgumentList '--sleep' -WorkingDirectory $Dir -WindowStyle Hidden -PassThru
    $script:stubs.Add($proc)
    Start-Sleep -Milliseconds 500
    Assert (-not $proc.HasExited) 'Stub server did not keep running'
    return $proc
}
function Stop-ServerStubs {
    foreach ($proc in $script:stubs) { if (-not $proc.HasExited) { $proc.Kill(); $null = $proc.WaitForExit(10000) } }
    $script:stubs.Clear()
}
function Test([string]$Name, [scriptblock]$Body) {
    try { & $Body; $results.Add([pscustomobject]@{name=$Name;passed=$true}); Write-Host "PASS $Name" }
    catch { $results.Add([pscustomobject]@{name=$Name;passed=$false;error=$_.Exception.Message}); Write-Host "FAIL $Name : $_" }
}
$removableNames = @('server','spill','inventor-2025-1234.json')
$keptNames = @('iptmcp.config.json','locales','baked','usage.jsonl','firm-profiles','logs','mcp-calls.jsonl','mcp-calls.version','send-code-journal.jsonl','journal','captures','notes.txt','custom')
function New-RootFixture {
    # The root stands in for %LOCALAPPDATA%\Bimwright\ipt-mcp; its parent stands
    # in for %LOCALAPPDATA%\Bimwright so the sibling server call log is per-test.
    $parent = Join-Path $testRoot ('Bimwright-' + [guid]::NewGuid().ToString('N'))
    $root = Join-Path $parent 'ipt-mcp'
    New-Item -ItemType Directory -Path "$root/locales", "$root/baked", "$root/firm-profiles", "$root/logs", "$root/server/current", "$root/spill", "$root/journal", "$root/captures", "$root/custom" -Force | Out-Null
    Set-Content "$root/iptmcp.config.json" '{}'
    Set-Content "$root/locales/strings.en.json" '{}'
    Set-Content "$root/baked/bake.db" 'db'
    Set-Content "$root/baked/tool.cs" 'cs'
    Set-Content "$root/usage.jsonl" '{}'
    Set-Content "$root/firm-profiles/f.json" '{}'
    Set-Content "$root/mcp-calls.jsonl" 'l'
    Set-Content "$root/mcp-calls.version" 'v'
    Set-Content "$root/send-code-journal.jsonl" 'l'
    Set-Content "$root/logs/a.log" 'l'
    Set-Content "$root/server/current/ipt-mcp.exe" 'exe'
    Set-Content "$root/inventor-2025-1234.json" '{}'
    Set-Content "$root/spill/x.json" '{}'
    Set-Content "$root/journal/j.json" '{}'
    Set-Content "$root/captures/c.png" 'png'
    Set-Content "$root/notes.txt" 'n'
    Set-Content "$root/custom/x.txt" 'x'
    Set-Content "$parent/ipt-mcp-calls.jsonl" 'l'
    return $root
}
function Invoke-Step4 {
    [CmdletBinding(SupportsShouldProcess=$true)]
    param([string]$Root, [switch]$KeepLogs, [switch]$Purge)
    Invoke-Step4-Discovery -Root $Root
}
function Assert-RootContents($Root, [string[]]$Kept) {
    $actual = @((Get-ChildItem -LiteralPath $Root -Force | Select-Object -ExpandProperty Name) | Sort-Object)
    $expected = @($Kept | Sort-Object)
    Assert (($actual -join ',') -eq ($expected -join ',')) ("Root contents differ. Expected [{0}] got [{1}]" -f ($expected -join ','), ($actual -join ','))
}
try {
    Test 'Uninstall default removes only server copies, discovery and spill' {
        $root = New-RootFixture
        $script:handled=@(); $script:skipped=@(); $script:failed=@()
        Invoke-Step4 -Root $root
        Assert-RootContents $root $keptNames
        Assert (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $root) 'ipt-mcp-calls.jsonl')) 'Sibling call log removed'
        Assert ($script:handled -contains 'step4-discovery') 'step4 not reported'
        Assert ($script:handled -notcontains 'step5-toolbaker (contained)') 'Kept ToolBaker data reported as removed'
    }
    Test 'Uninstall -KeepLogs matches default (logs already kept)' {
        $root = New-RootFixture
        $script:handled=@(); $script:skipped=@(); $script:failed=@()
        Invoke-Step4 -Root $root -KeepLogs
        Assert-RootContents $root $keptNames
    }
    Test 'Uninstall -Purge removes the whole root including ToolBaker data and the sibling call log' {
        $root = New-RootFixture
        $parent = Split-Path -Parent $root
        $script:handled=@(); $script:skipped=@(); $script:failed=@()
        Invoke-Step4 -Root $root -Purge
        Assert (-not (Test-Path $root)) 'Root still present after -Purge'
        Assert (-not (Test-Path -LiteralPath (Join-Path $parent 'ipt-mcp-calls.jsonl'))) 'Sibling call log kept under -Purge'
        Assert ($script:handled -contains 'step5-toolbaker (contained)') 'Removed ToolBaker data not reported'
    }
    Test 'Uninstall -Purge -KeepLogs keeps only logs' {
        $root = New-RootFixture
        $parent = Split-Path -Parent $root
        $script:handled=@(); $script:skipped=@(); $script:failed=@()
        Invoke-Step4 -Root $root -Purge -KeepLogs
        Assert-RootContents $root (@('logs','mcp-calls.jsonl','send-code-journal.jsonl','usage.jsonl'))
        Assert (Test-Path -LiteralPath (Join-Path $parent 'ipt-mcp-calls.jsonl')) 'Sibling call log removed under -KeepLogs'
        Assert ($script:handled -contains 'step5-toolbaker (contained)') 'Removed ToolBaker data not reported'
    }
    Test 'Uninstall -WhatIf removes nothing' {
        $root = New-RootFixture
        $script:handled=@(); $script:skipped=@(); $script:failed=@()
        Invoke-Step4 -Root $root -WhatIf
        Assert-RootContents $root ($keptNames + $removableNames)
    }
    Test 'Uninstall missing root skips step4' {
        $root = Join-Path $testRoot 'missing-root'
        $script:handled=@(); $script:skipped=@(); $script:failed=@()
        Invoke-Step4 -Root $root
        Assert ($script:skipped -contains 'step4-discovery') 'Missing root not reported as skipped'
        Assert (-not (Test-Path $root)) 'Missing root was created'
    }
    Test 'Uninstall root holding only removable items is removed' {
        $parent = Join-Path $testRoot ('Bimwright-' + [guid]::NewGuid().ToString('N'))
        $root = Join-Path $parent 'ipt-mcp'
        New-Item -ItemType Directory -Path "$root/server/0.2.0", "$root/spill" -Force | Out-Null
        Set-Content "$root/server/0.2.0/ipt-mcp.exe" 'exe'
        Set-Content "$root/spill/x.json" '{}'
        Set-Content "$root/inventor-2027-42.json" '{}'
        $script:handled=@(); $script:skipped=@(); $script:failed=@()
        Invoke-Step4 -Root $root
        Assert (-not (Test-Path $root)) 'Empty root still present'
    }
    Test 'Uninstall -Purge -KeepLogs deletes exactly the named entry' {
        $parent = Join-Path $testRoot ('Bimwright-' + [guid]::NewGuid().ToString('N'))
        $root = Join-Path $parent 'ipt-mcp'
        [IO.Directory]::CreateDirectory($root) | Out-Null
        [IO.File]::WriteAllText((Join-Path $root 'a.log'), 'l')
        [IO.File]::WriteAllText((Join-Path $root 'a[.]log'), 'x')
        $script:handled=@(); $script:skipped=@(); $script:failed=@()
        Invoke-Step4 -Root $root -Purge -KeepLogs
        Assert (Test-Path -LiteralPath (Join-Path $root 'a.log')) 'a.log was deleted'
        Assert (-not (Test-Path -LiteralPath (Join-Path $root 'a[.]log'))) 'a[.]log survived'
    }
    Test 'Uninstall handles a root path containing brackets' {
        $parent = Join-Path $testRoot 'Bimwright[1]'
        $root = Join-Path $parent 'ipt-mcp'
        [IO.Directory]::CreateDirectory((Join-Path $root 'server\0.2.0')) | Out-Null
        [IO.File]::WriteAllText((Join-Path $root 'server\0.2.0\ipt-mcp.exe'), 'exe')
        [IO.File]::WriteAllText((Join-Path $root 'inventor-2027-42.json'), '{}')
        [IO.File]::WriteAllText((Join-Path $root 'iptmcp.config.json'), 'db')
        $script:handled=@(); $script:skipped=@(); $script:failed=@()
        Invoke-Step4 -Root $root
        Assert (-not (Test-Path -LiteralPath (Join-Path $root 'server'))) 'server not removed'
        Assert (-not (Test-Path -LiteralPath (Join-Path $root 'inventor-2027-42.json'))) 'discovery file not removed'
        Assert (Test-Path -LiteralPath (Join-Path $root 'iptmcp.config.json')) 'iptmcp.config.json not kept'
    }
    Test 'IC-HST-03 Uninstall keeps a server copy a client runs from server\current and removes the rest' {
        $root = New-RootFixture
        $proc = Start-ServerStub "$root\server\current"
        try {
            $script:handled=@(); $script:skipped=@(); $script:failed=@()
            Invoke-Step4 -Root $root 3>$null 6>$null
            Assert (Test-Path -LiteralPath "$root/server/current/ipt-mcp.exe") 'Running server copy was deleted'
            Assert ($script:failed -contains 'step4-discovery') 'In-use copy not reported as failure'
            Assert (-not (Test-Path -LiteralPath "$root/spill") -and -not (Test-Path -LiteralPath "$root/inventor-2025-1234.json")) 'Other removables were not removed'
            Assert (Test-Path -LiteralPath "$root/iptmcp.config.json") 'Personal data removed'
        } finally { Stop-ServerStubs }
        Start-Sleep -Milliseconds 300
        $script:handled=@(); $script:skipped=@(); $script:failed=@()
        Invoke-Step4 -Root $root 6>$null
        Assert (-not (Test-Path -LiteralPath "$root/server")) 'Server copy not removed after the client exited'
    }
    Test 'IC-HST-03 Uninstall -Purge keeps the root while a client runs the server from server\current' {
        $root = New-RootFixture
        $proc = Start-ServerStub "$root\server\current"
        try {
            $script:handled=@(); $script:skipped=@(); $script:failed=@()
            Invoke-Step4 -Root $root -Purge 3>$null 6>$null
            Assert (Test-Path -LiteralPath "$root/server/current/ipt-mcp.exe") 'Running server copy was deleted'
            Assert (-not (Test-Path -LiteralPath "$root/iptmcp.config.json") -and -not (Test-Path -LiteralPath "$root/logs")) '-Purge did not remove the rest'
            Assert ($script:failed -contains 'step4-discovery') 'In-use copy not reported as failure'
        } finally { Stop-ServerStubs }
    }
} finally {
    Stop-ServerStubs
    $env:USERPROFILE = $savedUserProfile
    $env:APPDATA = $savedAppData
    $env:LOCALAPPDATA = $savedLocalAppData
    $report = [ordered]@{powershell=$PSVersionTable.PSVersion.ToString();uninstallerSha256=(Get-FileHash $uninstaller -Algorithm SHA256).Hash;results=@($results.ToArray())}
    if ($ResultPath) { $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $ResultPath -Encoding UTF8 }
    # Only remove the uniquely created test directory under the resolved temp root.
    $resolved = [IO.Path]::GetFullPath($testRoot)
    $tempRoot = [IO.Path]::GetFullPath($TestRootParent).TrimEnd('\') + '\'
    if (-not $resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test cleanup path' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
if (@($results | Where-Object { -not $_.passed }).Count) { throw 'Uninstaller regression tests failed' }
