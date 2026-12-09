# MCP Client Wiring and Multi-Instance Targeting

After running `install.ps1`, the gateway executable lives at a fixed per-user path:

`%LOCALAPPDATA%\Bimwright\ipt-mcp\server\current\ipt-mcp.exe`

`install.ps1 -Client <names>` (or `-Client all` for every detected client) adds this entry for you: Claude Code (`claude mcp add -s user`), Codex, Grok (`grok mcp add --scope user`), Cursor, VS Code, Cline, Gemini, Windsurf and others. Each edit keeps the other entries and comments and writes a `.bak` first; an entry that starts an older `ipt-mcp` server copy is repointed, and one that starts your own launcher is left unchanged. A client named in `-Client` that cannot be configured stops the install with exit 2 before anything changes; `-Client all` skips it and reports it. Without `-Client` no client config changes, so point each client you want to use at that fixed executable path. A project or local entry that may shadow the user entry is reported, never removed. Claude Desktop uses the `.mcpb` extension; `-Client claude-desktop` is refused.

## Standard MCP Client Configuration

Use this entry in `.mcp.json`, Claude Desktop (`claude_desktop_config.json`), Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw, or another stdio MCP client:

```json
{
  "mcpServers": {
    "ipt-mcp": {
      "command": "C:\\Users\\<user>\\AppData\\Local\\Bimwright\\ipt-mcp\\server\\current\\ipt-mcp.exe",
      "args": []
    }
  }
}
```

### Pin an Initial Inventor Instance

```json
{
  "mcpServers": {
    "ipt-mcp": {
      "command": "C:\\Users\\<user>\\AppData\\Local\\Bimwright\\ipt-mcp\\server\\current\\ipt-mcp.exe",
      "args": ["--target", "pid:12345"]
    }
  }
}
```

You can also pin a year via `--target 2027` or `BIMWRIGHT_INVENTOR_TARGET=2027` (refused with `AMBIGUOUS_TARGET` if multiple instances of that year are open).

### Read-Only Client Profile

```json
{
  "mcpServers": {
    "ipt-mcp": {
      "command": "C:\\Users\\<user>\\AppData\\Local\\Bimwright\\ipt-mcp\\server\\current\\ipt-mcp.exe",
      "args": ["--read-only", "--target", "pid:12345"]
    }
  }
}
```

### Narrowed Toolset Profile

```json
{
  "mcpServers": {
    "ipt-mcp": {
      "command": "C:\\Users\\<user>\\AppData\\Local\\Bimwright\\ipt-mcp\\server\\current\\ipt-mcp.exe",
      "args": ["--toolsets", "meta,query,assembly_query,drawing_query"]
    }
  }
}
```

## Multi-Instance Discovery and Target Pinning

Each running Inventor add-in writes a session descriptor to `%LOCALAPPDATA%\Bimwright\ipt-mcp\inventor-<year>-<pid>.json`.

1. Call `inventor_list_available_targets` to enumerate live Inventor instances (year, PID, transport, active document, and `selected` marker).
2. Call `inventor_switch_target(target="pid:<n>", verify=true)` to bind the intended instance and confirm its active document for writes.
3. Call `inventor_health(check_updates=true)` once at session start; keep later routine probes offline.

Important binding rules:

- The gateway auto-binds only when exactly one Inventor instance is live. With multiple instances open, tool calls return `AMBIGUOUS_TARGET` until you bind explicitly with `pid:<n>` or `id:<target_id>`.
- A bound session is never silently swapped to another process. If it exits, calls return `TARGET_LOST` until you switch explicitly.
- Leaving a running session that this gateway already selected requires `rebind=true` (otherwise `TARGET_REBIND_REQUIRED`); `auto` or a year selector never moves an existing selection.
- Malformed selectors return `INVALID_TARGET_SELECTOR`. `inventor_get_current_target` and `inventor_list_available_targets` never change the selection.
- Under `--read-only`, `inventor_switch_target` is not registered. Pass `--target pid:<n>` at startup, or run with a single Inventor instance open.
- Each toast card title shows the gateway, Inventor year, and latest calling agent (`ipt-mcp 2027 - Claude`), and hovering reveals `PID <n>` so you can match it to the selected session.

## Active Document Confirmation and Document Targeting

- **Confirmation before active-document writes:** Check the active document with the user, then call `inventor_switch_target(target="pid:<n>", verify=true)` once per session. Until confirmed, writes return `TARGET_UNCONFIRMED` without sending to Inventor.
- **Document change guard:** If another document becomes active after confirmation, writes return `DOCUMENT_CHANGED` (or `DOCUMENT_UNCONFIRMED`) without starting. Re-confirm with `inventor_switch_target(verify=true)` or pass the explicit `document` parameter.
- **Automatic confirmation move:** Creating or opening a document via `inventor_open_document`, `inventor_open_documents`, `inventor_new_part`, `inventor_new_assembly`, `inventor_new_drawing`, `inventor_new_sheet_fabrication_part`, or `inventor_create_part` moves confirmation to the newly activated document.
- **Server/add-in pairing:** Both server and add-in must support `document_target_v1`. Mismatched versions return `PAIRING_REQUIRED` on writes while reads continue to work; update both from the same release.
- **Explicit `document` targeting:** Document-level tools accept an optional `document` argument (full path, display name, file name, or unique substring of a document already in Inventor memory, including assembly references). It never opens or activates files implicitly, and ambiguous or unknown names return candidates.
