# Installation, Upgrades, and Build from Source

`ipt-mcp` runs locally on Windows and requires Autodesk Inventor 2022-2027 at tool-call time. The server executable (`ipt-mcp.exe`) is self-contained and has no Inventor SDK dependency.

## Client Setup ZIP (Recommended)

Download the client setup ZIP from [GitHub Releases](https://github.com/bimwright/ipt-mcp/releases/latest). Official packages include the self-contained MCP server and per-year Inventor add-ins compiled against real `Autodesk.Inventor.Interop.dll` assemblies (recorded in `manifest.json`). Never ship `SkipInventorReferenceCheck` shape-only DLLs.

Verify the companion `.zip.sha256` asset before extraction, then preview with `-WhatIf` before installing:

```powershell
$tag = (Invoke-RestMethod https://api.github.com/repos/bimwright/ipt-mcp/releases/latest).tag_name
$zip = "$env:TEMP\IptMcp.Setup-$tag-win-x64.zip"
$dir = "$env:TEMP\IptMcp.Setup-$tag-win-x64"
$asset = "https://github.com/bimwright/ipt-mcp/releases/download/$tag/IptMcp.Setup-$tag-win-x64.zip"
Invoke-WebRequest $asset -OutFile $zip
Invoke-WebRequest "$asset.sha256" -OutFile "$zip.sha256"
Expand-Archive $zip -DestinationPath $dir -Force

powershell -ExecutionPolicy Bypass -File "$dir\install.ps1" -WhatIf
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1"                       # add-in and server; no client config change
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1" -Client claude,cursor  # also configure these MCP clients
```

What `install.ps1` does:

- Refuses to run while any `Inventor.exe` process is running (close every Inventor window first).
- Deploys the Inventor add-in bundle to `%APPDATA%\Autodesk\ApplicationPlugins\Bimwright.Ipt.bundle\` with the add-in for each installed Inventor 2022-2027 year the package ships (`-Years` chooses). When no Inventor year can be detected it installs every packed year and warns `HOST_YEARS_UNKNOWN`; Inventor loads only the add-in of its own year. A year already installed is updated with it, and a year the package no longer ships is removed (`MANAGED_YEAR_DROPPED`).
- Removes stray per-user add-in manifests carrying `ipt-mcp` ClientIds. A machine-wide copy under `%ProgramData%` blocks the install until removed with administrator rights.
- Installs the server to the fixed per-user path `%LOCALAPPDATA%\Bimwright\ipt-mcp\server\current\ipt-mcp.exe`.
- Verifies installed bundle files byte-for-byte against the package, smoke-checks `ipt-mcp.exe --help`, and rolls back automatically on error.
- Changes MCP client configs only for the clients named with `-Client` (or `-Client all` for every detected client), with a `<file>.bak` backup first; without `-Client` it changes no client config and reports the server path. See [docs/mcp-client-wiring.md](mcp-client-wiring.md) and [AGENTS.md](../AGENTS.md).

### For agents: `-Inspect`, `-ResultPath` and exit codes

`install.ps1 -Inspect -ResultPath $env:TEMP\ipt-mcp-plan.json` reports the Inventor years found, the years in the package, what is installed now, the MCP clients found and the install plan, and changes nothing. Every run with `-ResultPath <file>` writes a JSON result (schema `bimwright.install/v1`) with per-add-in, server and client outcomes and `next_steps`. Keep the result file outside the Setup folder: a file left there fails the next install's package check, so a path inside it is refused with exit 2 and no result file. Exit codes: 0 done, 1 unexpected error or a parameter PowerShell could not bind (no result file), 2 invalid arguments (`uninstall.ps1` without `-Yes`, whose result lists the plan; a client named in `-Client` that cannot be configured; a result path inside the Setup folder), 10 Inventor running, 11 blocked by the machine, 20 damaged Setup ZIP, 30 no Inventor year to install or a `-Years` year the package does not ship, 40 partly done, 50 failed and rolled back, 60 rollback incomplete. Codes 2-30 and 50 mean nothing changed. The same flow is in [AGENTS.md](../AGENTS.md).

Do **not** install with `dotnet tool install -g Bimwright.Ipt.Server`; that is not the supported client installation because it does not deploy or pair the Inventor add-in bundle.

## Upgrades and Legacy Migration

Upgrading keeps the fixed `server\current\ipt-mcp.exe` path, so connected MCP clients only need a restart after installation:

1. Check eligibility via `inventor_health(check_updates=true)` (require `update_guidance.mode=prepare_update` and `bundle_update_proposal_allowed=true`; see [docs/safety.md](safety.md)).
2. Close Inventor and run the new release's `install.ps1 -WhatIf`, then `install.ps1` without uninstalling first.
3. Restart Inventor and restart your MCP client, then verify loaded identities with `inventor_health`.

If older versioned server copies (`server\<version>\ipt-mcp.exe`) remain from earlier installers, repoint your MCP clients to `server\current\ipt-mcp.exe` and clean them up:

```powershell
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1" -PruneOldServers
```

## Uninstall and Rollback

Full uninstall (removes add-in bundle, stray manifests, the `ipt-mcp` entry in every MCP client that has one, server binaries, discovery files, and spill cache; keeps personal settings, ToolBaker data, logs, and captures by default). It never prompts: without `-Yes` it changes nothing and exits 2. A client entry it cannot remove is reported with exit 40:

```powershell
powershell -ExecutionPolicy Bypass -File "$dir\uninstall.ps1" -WhatIf
powershell -ExecutionPolicy Bypass -File "$dir\uninstall.ps1" -Yes
```

Delete all personal data under `%LOCALAPPDATA%\Bimwright\ipt-mcp\` as well (combine `-KeepLogs` to preserve log files):

```powershell
powershell -ExecutionPolicy Bypass -File "$dir\uninstall.ps1" -Yes -Purge
powershell -ExecutionPolicy Bypass -File "$dir\uninstall.ps1" -Yes -Purge -KeepLogs
```

Remove only the Inventor add-in bundle (keeps server executable and user data):

```powershell
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1" -Uninstall
```

## Build from Source

Building and testing the **server** requires Windows and the .NET 10 SDK, with no Inventor installation required. Building a **per-version add-in** requires the matching .NET SDK plus `Autodesk.Inventor.Interop.dll`.

```powershell
# Server and host-free unit tests (no Inventor installation required):
dotnet build src/server -c Debug
dotnet test tests/Bimwright.Ipt.Tests -c Debug

# Legacy TFM compatibility check using an installed interop directory:
dotnet build src/plugin-inv24 -c Debug /p:InventorInteropDir="C:\Program Files\Common Files\Autodesk Shared\Extensions 2027\Framework\Interop"

# Native Inventor 2027 add-in compile (requires .NET 10 SDK and 2027 interop):
dotnet build src/plugin-inv27 -c Debug

# Package a client setup ZIP. Without -Years it needs the real interop for every year 2022-2027
# (what a release ships) and stops if one is missing; -Years packages only the years listed:
pwsh -NoProfile -File .\scripts\package-client-setup.ps1 -Years 2026
pwsh -NoProfile -File .\scripts\package-bundle.ps1
```

Key build notes:

- Default interop hint path: `C:\Program Files\Common Files\Autodesk Shared\Extensions <year>\Framework\Interop\Autodesk.Inventor.Interop.dll`.
- Always close Inventor before deploying add-in DLLs.
- Use 4-digit calendar years (`2022-2027`) everywhere, never legacy version codes.

## Not Redistributed

This repository does **not** redistribute Autodesk Inventor binaries, SDKs, or `Autodesk.Inventor.Interop.dll`. Running the gateway against Inventor requires a licensed local Autodesk Inventor installation.
