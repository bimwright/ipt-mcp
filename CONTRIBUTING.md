# Contributing to Bimwright Inventor MCP

Thanks for your interest. Bimwright Inventor MCP is an open-source (Apache-2.0) MCP gateway for
Autodesk Inventor 2022–2027. Open an issue before a large PR so we can agree on scope.

## Dev setup

### Prereqs

- Windows 10/11 (Autodesk Inventor is Windows-only).
- .NET Framework 4.8 Developer Pack — required to compile the `net48` add-ins (2022–2024).
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) — required for the server, tests and
  every modern add-in: the 2025/2026 add-ins (`net8.0-windows7.0`) and the 2027 add-in
  (`net10.0-windows7.0`). The .NET 8 runtime is needed only to run the net8 toast host tests.
- Visual Studio 2022+ or JetBrains Rider.
- One or more Autodesk Inventor installations (2022–2027) for runtime testing only.

Nothing here needs Inventor to compile: the server has no Inventor reference, and the add-ins take the
Inventor API from NuGet.

### Clone + build

```bash
git clone https://github.com/bimwright/ipt-mcp.git
cd ipt-mcp

# Server + tests (no Inventor required):
dotnet build src/IptMcp.sln -c Debug
dotnet test  tests/Bimwright.Ipt.Tests -c Debug

# One Inventor year's add-in:
dotnet build src/plugin-inv27 -c Debug
```

`src/InventorReferences.targets` pins the API packages to each year's first release. Do not raise them
to an update: an add-in built against an update does not load on a machine without it. After a change in
`src/shared/`, build all six add-ins; the API differs between years. `/p:InventorInteropDir=<folder>`
builds against local DLLs instead.

**Close every running Inventor before deploying add-in DLLs** — Inventor holds file locks on loaded
add-ins. The per-user bundle deploys to
`%APPDATA%\Autodesk\ApplicationPlugins\Bimwright.Ipt.bundle\`.

> Autodesk Inventor binaries and SDK/interop DLLs are **not** redistributed by this repo or its
> Setup package. The NuGet reference packages are used only to compile.

## Project layout

See [ARCHITECTURE.md](ARCHITECTURE.md) for the conceptual model. Quick reference:

| Path | What lives here |
|------|-----------------|
| `src/server/` | MCP server, tool registration, stdio entry points; **no Inventor reference** |
| `src/server/Tools/` | `[McpServerToolType]` classes, one per toolset/domain |
| `src/shared/Contracts/` | API-agnostic envelope/result/error/descriptor + response guard |
| `src/shared/Infrastructure/` | `CommandDispatcher`, `IInventorCommand`, `InventorCommandContext` |
| `src/shared/Transport/` | `ITransportServer`, TCP + Named-Pipe NDJSON transports, descriptor writer |
| `src/shared/Plugin/` | `InventorAddInServer`, `InventorStaDispatcher`, partial command registry |
| `src/shared/Handlers/` | one file per wire command (the Inventor API implementation) |
| `src/shared/Security/` | `SecretMasker`, `ErrorSanitizer` |
| `src/shared/ToolBaker/` | Roslyn-based self-evolution engine + safety policy |
| `src/plugin-inv22..24/` | net48 add-in shells (TCP transport) |
| `src/plugin-inv25..27/` | net8 / net10 add-in shells (Named Pipe transport) |
| `tests/Bimwright.Ipt.Tests/` | xUnit tests (pure .NET 10, no Inventor API) |

## Adding a new MCP tool

1. Write the handler in `src/shared/Handlers/<Domain>/<Verb><Noun>Handler.cs` implementing
   `IInventorCommand` (`Name`, `IsReadOnly`, `Execute`). Cast `ctx.Application` to
   `Inventor.Application`; never call the ROT / `GetActiveObject`. Return DTOs (anonymous objects or
   `JObject`) — never serialize Inventor API objects. Convert mm↔cm via
   `src/shared/Handlers/UnitConvert.cs` (Inventor's internal length unit is centimetres).
2. Register it in the matching partial registrar
   `src/shared/Plugin/InventorCommandRegistry.<Domain>.cs` (`add(new YourHandler());`).
3. Add an `[McpServerTool(Name = "inventor_<wire>")]` method on the owning toolset class under
   `src/server/Tools/`. The wire command sent to the add-in is the snake_case name minus the
   `inventor_` prefix. Keep `ServerInstructions` under 2,048 UTF-8 bytes, each tool description
   under 4,096 characters/bytes, and each parameter description under 2,048 UTF-8 bytes.
4. Cover non-trivial logic with an xUnit test, including the registration/read-only snapshot.
5. Smoke test in at least one Inventor version before the PR (see
   [`docs/testing/manual-smoke.md`](docs/testing/manual-smoke.md)).

## Adding a UI language

On-screen text of the add-in lives in `src/shared/Localization/`; English (`L.cs`) is the reference and the fallback.

1. Copy `L.Es.cs` to `L.<Code>.cs`, rename its nested class and translate the values. Keep the keys and the
   `{placeholders}`.
2. Add one line to `Catalogs` in `L.cs`: code, the language's own name, a fallback culture and the table.

The Status dialog, the `uiLanguage` setting and `auto` pick it up from there, and the tests check every catalog for
missing keys, placeholders and labels that do not fit. Never use `L.T` for text that an agent reads.

## Coding style

- Match the surrounding code; existing handlers are the authoritative reference.
- DTOs are anonymous objects or `JObject`s with lowercase JSON property names.
- Comments explain *why*, not *what*.
- Server tool registration lives once in `Program.cs`; add-in handler registration uses the
  per-domain partial registrars so no shared `Build()` list is edited concurrently.

## Commit + PR

- This repository is public. Keep private design notes, plans, handoffs, review
  transcripts and raw diagnostic evidence outside the checkout, including worktrees.
  Only product documentation and reproducible contributor instructions belong here.
- Run `pwsh -NoProfile -File scripts/check-public-tree.ps1` before publishing.
  New public document paths require an explicit review of the script's allowlist.
- One logical change per commit. Commit messages start with a short scope prefix
  (e.g. `handlers:`, `transport:`, `docs:`).
- Open a PR against `master`. CI (server-only build + tests) must be green.
- Include a "Tested with" line: which Inventor year(s) you smoke-tested, if any.

## Code of Conduct

Be kind. Assume good faith. See [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)
([Contributor Covenant v2.1](https://www.contributor-covenant.org/version/2/1/code_of_conduct/)).
