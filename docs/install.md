# Installation, Upgrades, and Build from Source

`ipt-mcp` runs locally on Windows and requires Autodesk Inventor 2022-2027 at tool-call time. The server executable (`ipt-mcp.exe`) is self-contained and has no Inventor SDK dependency.

Each release has a Windows Setup (`.exe`, see [Windows Setup](#windows-setup-exe)) and a Setup ZIP with the same files.

## Client Setup ZIP (Recommended)

Download the client setup ZIP from [GitHub Releases](https://github.com/bimwright/ipt-mcp/releases/latest). Official packages include the self-contained MCP server and per-year Inventor add-ins for 2022-2027, each compiled against the API of that year's first release (years recorded in `manifest.json`). Live verification covers Inventor 2024-2027; Inventor 2022 and 2023 add-ins are build-verified against their Autodesk-signed API assemblies only.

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
- Deploys the Inventor add-in bundle to `%APPDATA%\Autodesk\ApplicationPlugins\Bimwright.Ipt.bundle\` with the add-in for each installed Inventor 2022-2027 year the package ships (`-Years` chooses). When no Inventor year can be detected it installs every packed year and warns `HOST_YEARS_UNKNOWN`; Inventor loads only the add-in of its own year. With `-Years` only those years change and another installed year stays as it is; without it, a year already installed is updated too, and a year the package no longer ships is removed (`MANAGED_YEAR_DROPPED`).
- Removes stray per-user add-in manifests carrying `ipt-mcp` ClientIds. A machine-wide copy under `%ProgramData%` blocks the install until removed with administrator rights.
- Installs the server to the fixed per-user path `%LOCALAPPDATA%\Bimwright\ipt-mcp\server\current\ipt-mcp.exe`.
- Verifies installed bundle files byte-for-byte against the package, smoke-checks `ipt-mcp.exe --help`, and rolls back automatically on error.
- Changes MCP client configs only for the clients named with `-Client` (or `-Client all` for every detected client), with a `<file>.bak` backup first; without `-Client` it changes no client config and reports the server path. See [docs/mcp-client-wiring.md](mcp-client-wiring.md) and [AGENTS.md](../AGENTS.md).

### If Inventor blocks the add-in

Inventor blocks a new add-in until you allow it. It may ask on the first start, or block it without a message; the agent then finds no Inventor target. In Inventor:

1. Open **Tools > Add-Ins**.
2. Select **Bimwright Inventor MCP &lt;year&gt;**.
3. Clear **Block**, then tick **Loaded/Unloaded** and **Load Automatically**.
4. Click **OK** and restart Inventor. The add-in does not load in the session in which you allowed it.

Inventor remembers the choice per user and year.

### For agents: `-Inspect`, `-ResultPath` and exit codes

`install.ps1 -Inspect -ResultPath $env:TEMP\ipt-mcp-plan.json` reports the Inventor years found, the years in the package, what is installed now, the MCP clients found and the install plan, and changes nothing. Every run with `-ResultPath <file>` writes a JSON result (schema `bimwright.install/v1`) with per-add-in, server and client outcomes and `next_steps`. Keep the result file outside the Setup folder: a file left there fails the next install's package check, so a path inside it is refused with exit 2 and no result file. Exit codes: 0 done, 1 unexpected error or a parameter PowerShell could not bind (no result file), 2 invalid arguments (`uninstall.ps1` without `-Yes`, whose result lists the plan; a client named in `-Client` that cannot be configured; a result path inside the Setup folder), 10 Inventor running, 11 blocked by the machine, 20 damaged Setup ZIP, 30 no Inventor year to install or a `-Years` year the package does not ship, 40 partly done, 50 failed and rolled back, 60 rollback incomplete. Codes 2-30 and 50 mean nothing changed. The same flow is in [AGENTS.md](../AGENTS.md).

Do **not** install with `dotnet tool install -g Bimwright.Ipt.Server`; that is not the supported client installation because it does not deploy or pair the Inventor add-in bundle.

## Windows Setup (.exe)

From v2.6.1, `IptMcp.Setup-v<version>-win-x64.exe` is the same package with a wizard in front. Every step is done by the `install.ps1` and `uninstall-all.ps1` described on this page, so the result, the checks and the rollback are the same.

1. Compare the file with its `.sha256` asset: `Get-FileHash .\IptMcp.Setup-v<version>-win-x64.exe`. The file is not code-signed yet, so Windows SmartScreen may show a warning.
2. Close Inventor and run the file as your normal Windows user. It needs no administrator rights.
3. Choose the Inventor versions to add or update. A version you leave unticked stays as it is. If it already has ipt-mcp, its older add-in then runs with the newer server, and some tools may not work there until you update it too.
4. Tick the AI apps to connect. None is ticked for you, and an app that already starts this server needs no tick. Claude Desktop uses the `.mcpb` extension from the same [GitHub release](https://github.com/bimwright/ipt-mcp/releases/latest) instead.
5. Check the plan and click **Install**. Nothing changes before that. The last page says what is left to do, including how to [allow the add-in](#if-inventor-blocks-the-add-in) in Inventor; "installed" does not mean that Inventor and your AI app are connected yet, so finish with the verification step of the [README quick start](../README.md#quick-start).

**Update:** run the newer `.exe`, or let an agent run the newer ZIP. Both update the same installation.

**Remove:** open **Windows Settings > Apps > Installed apps > ipt-mcp > Uninstall**. The downloaded `.exe` is not needed. It removes the same parts as `uninstall-all.ps1 -Yes` and asks whether to keep your settings and history; keeping them is the default.

Switches for an unattended run, for example by an IT administrator for the signed-in user:

| Command | Effect |
|---|---|
| `IptMcp.Setup-v<version>-win-x64.exe /VERYSILENT /SUPPRESSMSGBOXES` | Install for every detected Inventor version (every packed version when none is detected); connect no AI app |
| `... /YEARS=2025,2026` | Only these Inventor versions; another one that already has ipt-mcp stays as it is |
| `... /CLIENTS=codex,vscode` | Also connect these AI apps, with the names `install.ps1 -Client` takes |
| `... /LOG="C:\path\setup.log"` | Write the log there instead of `%TEMP%` |
| `"%LOCALAPPDATA%\Bimwright\ipt-mcp\setup\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES` | Remove ipt-mcp and keep user data; add `/PURGE` to delete user data too |

A silent install that cannot finish (Inventor is open, an AI app cannot be configured) ends with a non-zero exit code and changes nothing. A silent removal also changes nothing while Inventor is open; if another program still uses a file, it removes the rest, ends with a non-zero exit code and stays in Installed apps, so run it again after closing that program. AI agents should keep using the ZIP, which reports a JSON result.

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

If you installed with the Windows Setup, use **Windows Settings > Apps > Installed apps > ipt-mcp**. The script below works for both kinds of installation and removes that entry as well.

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

Building and testing the **server** requires Windows and the .NET 10 SDK, with no Inventor installation required. Building a **per-version add-in** needs no Inventor either: the Inventor API assemblies come from NuGet (`TylerWarner.Inventor.Api.*`, see `src/InventorReferences.targets`). The 2022-2024 add-ins also need the .NET Framework 4.8 Developer Pack.

```powershell
# Server and host-free unit tests (no Inventor installation required):
dotnet build src/server -c Debug
dotnet test tests/Bimwright.Ipt.Tests -c Debug

# One Inventor year's add-in:
dotnet build src/plugin-inv27 -c Debug

# Package a client setup ZIP. Without -Years it packages every year 2022-2027 (what a release ships):
pwsh -NoProfile -File .\scripts\package-client-setup.ps1 -Years 2026
pwsh -NoProfile -File .\scripts\package-bundle.ps1

# Then the Windows Setup (.exe) from the files of that ZIP:
pwsh -NoProfile -File .\scripts\package-windows-setup.ps1
pwsh -NoProfile -File .\tests\installer\verify-windows-setup.ps1 -Setup .\build\client-setup\IptMcp.Setup-v<x.y.z>-win-x64.exe
```

`package-windows-setup.ps1` needs [Inno Setup](https://jrsoftware.org/isinfo.php) 6.5.2 or a later 6.x. It builds the Windows Setup from the stage folder that `package-client-setup.ps1` left behind, so run it right after that script; the `.exe` and the ZIP of a release must come from the same run. `verify-windows-setup.ps1` installs into a disposable profile but registers the Installed apps name of that `.exe` for a moment; on a machine you use, build a second `.exe` with `-OutputDir <temp> -AppId <test name>` and pass the same `-AppId` and `-Stage` to the verifier. The wizard (`scripts/windows-setup/`) holds no install logic: change `install.ps1` or `uninstall-all.ps1` instead.

Key build notes:

- The API packages are pinned to each year's first release (`<year>.0.0`). An add-in built against an Inventor update does not load on a machine without that update.
- The packages are published by a third party; `package-client-setup.ps1` stops if their DLLs are not signed by Autodesk. They are used only to compile and are never packaged.
- `/p:InventorInteropDir=<folder>` builds against local DLLs instead, for example `C:\Program Files\Autodesk\Inventor 2026\Bin`.
- Always close Inventor before deploying add-in DLLs.
- Use 4-digit calendar years (`2022-2027`) everywhere, never legacy version codes.

## Not Redistributed

This repository does **not** redistribute Autodesk Inventor binaries, SDKs, or `Autodesk.Inventor.Interop.dll`. Running the gateway against Inventor requires a licensed local Autodesk Inventor installation.
