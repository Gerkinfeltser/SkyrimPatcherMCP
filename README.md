# SkyrimModdingMcp

MCP server for plain-language Skyrim mod conflict detection and patching, built on [Mutagen](https://github.com/Mutagen-Modding/Mutagen). This is the read-only MVP slice: it reads a Mod Organizer 2 profile directly (no VFS) and exposes the resolved load order as MCP tools.

## Why no VFS

MO2's virtual file system is flaky for long-running processes, and an MCP server is exactly that. Instead we parse MO2's own bookkeeping:

- `profiles/<profile>/loadorder.txt` — full plugin order, including force-loaded base masters
- `profiles/<profile>/plugins.txt` — managed plugins; `*` prefix = enabled
- `profiles/<profile>/modlist.txt` — mod folders, highest priority first; `+` enabled, `-` disabled, `*` unmanaged
- `ModOrganizer.ini` — selected profile, game path, optional directory overrides (`@ByteArray(...)` values handled)

Physical file resolution mirrors MO2 priority: `overwrite/` first, then enabled mods in modlist order, then the game `Data` folder. Plugins absent from `plugins.txt` but present in `loadorder.txt` are force-loaded base/CC content and treated as always enabled.

## Tools

| Tool | What it does |
| --- | --- |
| `list_profiles` | Lists MO2 profiles and which is selected |
| `list_load_order` | Resolved load order with source mod + physical path per plugin. Paged (`offset`/`limit`, default 200), filterable (`filter`), `includeDisabled` |
| `get_plugin_header` | Opens one plugin with Mutagen (read-only overlay): author, masters, record count, ESM/ESL flags. Proves the Mutagen pipeline end-to-end |

All tools take optional `mo2Root` / `profile` parameters, falling back to the `MO2_ROOT` environment variable and MO2's selected profile.

## Build & run

Requires the .NET 8 SDK (or newer).

```
cd SkyrimModdingMcp
dotnet build
```

Register with Claude Code (or any MCP client) as a stdio server:

```json
{
  "mcpServers": {
    "skyrim-modding": {
      "command": "dotnet",
      "args": ["run", "--project", "C:\\Modding\\Lorerim\\SkyrimModdingMcp"],
      "env": { "MO2_ROOT": "C:\\Modding\\Lorerim" }
    }
  }
}
```

For faster startup after the first build, point `command` at the built exe in `bin/Debug/net8.0/` instead of `dotnet run`.

Quick smoke test without an MCP client: `npx @modelcontextprotocol/inspector dotnet run --project .`

## Pinned versions — read before bumping

- `ModelContextProtocol` **1.3.0** (stable). Hosting pattern: `AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly()`, attribute-based tools (`[McpServerToolType]` / `[McpServerTool]`).
- `Mutagen.Bethesda.Skyrim` **0.53.1** (latest stable as of Feb 2026). Mutagen is pre-1.0 and code-generated — API names used here (`SkyrimMod.CreateFromBinaryOverlay`, `ModHeader.Stats`, `MasterReferences`) were written against this version. If the first build reports missing members, fix against the installed version's IntelliSense rather than bumping blindly.

## Safety

This slice is strictly read-only: profile files are parsed as text, plugins are opened as memory-mapped binary overlays. Nothing in the MO2 folder is ever written. Future write tools (patch generation) will write only to new plugins, with backups and dry-run previews.

## Next steps

1. Round-trip this against the live setup (list load order, header-check a few plugins).
2. `get_conflicts(recordType, plugin?)` — build a Mutagen `LoadOrder`/link cache from the resolved physical paths and report records with multiple overrides (what xEdit paints red). Note: with 3500+ plugins, build the load order from binary overlays and expect ESL-flagged plugins.
3. `create_patch(...)` — new-plugin-only writes, backup + dry-run first.
4. Optional xEdit shell-out (QuickAutoClean) as a separate, clearly-labeled tool.
