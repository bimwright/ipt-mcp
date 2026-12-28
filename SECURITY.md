# Security Policy

## Supported Versions

Security updates are provided for the latest stable release series only. Development builds must be identified by source commit and server/add-in build identity when reporting a problem.

## Threat Model

`ipt-mcp` runs locally only. The MCP server talks to each in-process Inventor add-in over an
authenticated localhost transport — **TCP on `127.0.0.1` for Inventor 2022–2024 (net48)** and a
**Named Pipe for Inventor 2025–2027 (net8/net10)**. The attack surface is:

- Local processes that can read the discovery files
  (`%LOCALAPPDATA%\Bimwright\ipt-mcp\inventor-2022-*.json` .. `inventor-2027-*.json`).
- Local processes that can connect to the per-target TCP port or Named Pipe.
- Code executed via `inventor_send_code` or materialized by the ToolBaker engine.

## Mitigations in place

### Per-session token authentication and peer binding
- Each Inventor add-in session generates a cryptographic random token.
- The token is persisted alongside the transport endpoint in the discovery file.
- Every request must carry the valid token in the command envelope — otherwise it is rejected with
  `UNAUTHORIZED`.
- Unauthenticated connections that stay idle beyond the pre-auth limit (15 seconds) or send
  non-JSON frames are dropped immediately before command dispatch.
- On Inventor 2025–2027, the add-in binds its Named Pipe with `PipeOptions.CurrentUserOnly` and
  `FirstPipeInstance`, rejects remote SMB pipe clients (`GetNamedPipeClientComputerNameW`), and
  the gateway verifies the pipe server PID matches the discovered Inventor process before sending
  the authentication token (using `TokenImpersonationLevel.Identification` and `CurrentUserOnly`).
  An MCP client and Inventor must run under the same Windows user and elevation level.
- Client disconnect cancels queued, unstarted STA work before it reaches Inventor's main thread.
- Discovery and call-log locks use per-session `Local\` mutex names instead of machine-wide
  `Global\` names.

### Input validation and path policy
- `--target` is validated against the 4-digit calendar years `2022`–`2027`; legacy version codes
  are rejected.
- `ToolArgumentGuard` (`BW-ARGS-001`) validates `tools/call` arguments against each tool's JSON
  schema before dispatch: missing required keys and unknown keys on mutating tools (or
  safety/scope keys on read-only tools) return `INVALID_ARGUMENT` before reaching the add-in,
  recording only clipped key names in logs and activity reports.
- `inventor_batch_execute` validates every sub-command against the active session's tool policy
  (`--read-only`, `--toolsets`, `--disable-send-code`, `--disable-toolbaker`) before dispatch,
  rejecting disallowed sub-commands with `TOOL_DISABLED`.
- `ExportPathPolicy` validates caller-supplied file and folder paths across export, save-as,
  open/import, Excel, iPart, and external iLogic rule handlers: literal UNC/device paths,
  wildcards, control characters, NTFS alternate data streams (`:`), symbolic links and directory
  junctions are rejected, canonical paths are resolved via `GetFinalPathNameByHandleW`, and writes
  into protected directories (`%LOCALAPPDATA%\Bimwright` except generated raster captures,
  Autodesk/Inventor add-in folders, Startup, Windows, Program Files, MCP client config directories,
  `.ssh`) are refused in addition to enforcing allowed export roots.
- Inline MCP `ImageContentBlock` attachment for `inventor_capture_view` and
  `inventor_capture_sheet` re-validates returned paths through `ExportPathPolicy`, uses bounded
  reads within the transport cap, and verifies the add-in's `sha256` digest when present.
- Missing or corrupt `--config <path>` files fail closed at startup instead of falling back to
  defaults, and `--local-app-data` rejects UNC/device paths.
- Handler parameters are validated before dispatch; invalid input returns `INVALID_ARGUMENT`.
- The transport bounds NDJSON messages by exact UTF-8 wire bytes (`NdjsonLineReader`, 1 MiB
  inbound request cap).
- Responses exceeding the configured limit (`--max-response-bytes`, default 5 MB) return
  `RESPONSE_TOO_LARGE`.

### Secret masking
- `SecretMasker` and `BakeRedactor` redact API keys (`sk-*`, `AKIA*`/`ASIA*`, `gh[pousr]_*`/`github_pat_*`), Bearer tokens, full multiline/JSON-escaped/truncated PEM private key blocks, passwords (quoted, escaped JSON, and unquoted key-value pairs), and auth tokens in log and diagnostic output.
- `ErrorSanitizer` and `McpFeatureLogging` strip Windows/UNC/Unix absolute paths and Inventor filenames from errors and diagnostic logs (`ipt-mcp.log`); only document/output paths the user explicitly requested are surfaced. See [PRIVACY.md](PRIVACY.md) for local storage and outbound update-check controls.

### Network binding
- TCP listener (2022–2024): `127.0.0.1` only, never `0.0.0.0`. Unlike Named Pipes on Inventor
  2025–2027, loopback TCP does not provide a kernel peer-PID check before token transmission;
  on shared multi-user Windows hosts, prefer Inventor 2025–2027 (Named Pipe with
  `CurrentUserOnly` and server PID verification).
- Named Pipe (2025–2027): local pipe only; chosen specifically to avoid the Windows
  loopback-firewall prompt and enforce same-user, same-elevation peer binding.

### Dynamic code paths (`inventor_send_code`, ToolBaker)
- `inventor_send_code` is enabled by default. `--disable-send-code` hides the code toolset;
  `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE=1` rejects execution in the host with
  `SEND_CODE_DISABLED`. `--read-only` also removes it.
- Run with `--read-only`, or both `--disable-send-code --disable-toolbaker`, for profiles
  that must not expose dynamic-code execution.
- Both `send_code` and baked-tool source pass the `BakeCompilerPolicy` banned-API gate
  (no file/process/network/environment APIs, no invoke/load-style reflection, and only
  LINQ-to-Objects — `System.Linq.Expressions`, `Queryable`, and Parallel LINQ are rejected) before
  compilation. The gate is a best-effort token scan, not a sandbox: file writes performed
  *through the Inventor API itself* (`SaveAs`, `SaveCopyAs`, translator add-ins) are
  **not** constrained by `ExportPathPolicy` (which only governs the typed export tools).
  The host Inventor process is the trust boundary — treat `send_code` as full local trust.
- On Inventor 2025–2027 (.NET 8/10), `send_code` loads compiled dynamic assemblies in a
  collectible `AssemblyLoadContext` (`SendCodeAssemblyLoader`) and detaches return values into
  JSON-safe data before unloading, preventing unbounded assembly accumulation across repeated runs.
- ToolBaker stores baked tool definitions in the per-user SQLite database (`BakeDb`) and
  executes them on demand (no startup C# baked-tool file loader). Baked tool names must match
  `[a-z][a-z0-9_]{2,63}` and exclude Windows reserved device names (`ToolCompiler.IsValidToolName`).
  With ToolBaker disabled (`--disable-toolbaker` or `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_TOOLBAKER=1`),
  both server and add-in reject baked-tool commands with `TOOLBAKER_DISABLED`.
- Baked-tool execution is restricted by `BakedToolDispatchAuthorizer` to read-only query commands
  and may never re-enter the platform layer. The exception is a script baked tool (a `send_code`
  script the user accepted): it runs as `send_code` and is refused wherever `send_code` is
  disabled or the connection is read-only, so it adds no execution path beyond `send_code`.
- See [`docs/toolbaker.md`](docs/toolbaker.md) for the full model.
- ToolBaker and `send_code` run under the host Inventor process trust boundary. Treat them as
  trusted-operator-only.

## Reporting a vulnerability

**Please do not open a public GitHub issue for security-sensitive reports.**

Report vulnerabilities privately using [GitHub Private Vulnerability Reporting](https://github.com/bimwright/ipt-mcp/security/advisories/new) (Security tab → Report a vulnerability).

Include:
- Version (server + add-in) and Inventor year.
- Reproduction steps.
- Impact assessment (local vs remote, auth required, user interaction).

Do not publish proof-of-concept exploits in public channels until a fix has shipped.

## Disclosure timeline

- Acknowledgement within 72 hours of report.
- Assessment + fix target within 14 days for high-severity issues (auth bypass, RCE).
- Coordinated disclosure via GitHub Security Advisory with CVE assignment where applicable.

### Call logging and source privacy

Call-log files are off by default. `--enable-call-log` / `--disable-call-log` control
both the server and plug-in; the host kill switch `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_CALL_LOG=1`
can only disable recording. Bodies are replaced with length/hash metadata, including
nested code modules. In-memory History is separate; its re-runs do not persist logs.
Caching and TTL body journaling remain separate opt-ins, both off by default.
Explicitly saved code modules reject credential-like source values before compilation/storage.
The same source masker is used as for baked source; the long-token heuristic can reject
non-secret constants too. Remove embedded credentials rather than persisting them.

The active document transaction in `send_code` covers that document only. Operations
on other documents, creation/closing, and external files cannot be rolled back by
the wrapper. Returned `mutation_applied: null` means readback is required; do not
retry a write merely to recover missing output.
