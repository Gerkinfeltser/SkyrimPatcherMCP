# Skyrim Patcher MCP

An MCP (Model Context Protocol) server for plain-language Skyrim load-order analysis, conflict patching, and modpack integration, built on [Mutagen](https://github.com/Mutagen-Modding/Mutagen). Connect it to an MCP client like Claude Code or Claude Desktop and work on your load order conversationally: *"what conflicts with this mod?"*, *"make my new helmet fit into this modpack"*, *"patch these spawns out"*.

It reads a Mod Organizer 2 installation directly (no VFS) and exposes 19 tools covering inspection, conflict detection, field-level diffing, patch creation and updating, item adaptation and distribution, SPID/KID config reading, and load-order health.

## Requirements

- Windows (plugin files are accessed via memory-mapped overlays; paths and clients assume Windows)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) or newer
- A **portable Mod Organizer 2** instance (the folder containing `ModOrganizer.exe`, `mods\`, and `profiles\`)
- Skyrim Special Edition / Anniversary Edition (the server parses plugins as `SkyrimRelease.SkyrimSE`; VR and Legendary Edition are untested)
- An MCP client (Claude Code, Claude Desktop, or any other MCP-capable client)

Tested against a live 3,500+ plugin Wabbajack modlist.

## Installation

```
git clone <this repo>
cd SkyrimPatcherMcp
dotnet build -c Release
```

The server binary lands at `bin\Release\net8.0\SkyrimPatcherMcp.exe`.

### Telling the server where your MO2 is

Every tool resolves the MO2 root in this order:

1. Explicit `mo2Root` tool parameter (an agent can always pass it)
2. The `MO2_ROOT` environment variable — the recommended setup
3. Auto-detection: walking up from the server executable until a folder containing `ModOrganizer.ini` is found (works if you place this project inside your MO2 folder)

The active MO2 profile is detected automatically from `ModOrganizer.ini`; every tool also takes an optional `profile` parameter.

### Register with Claude Code

```
claude mcp add --transport stdio --scope user --env MO2_ROOT=C:\path\to\your\MO2 skyrim-patcher -- C:\path\to\SkyrimPatcherMcp\bin\Release\net8.0\SkyrimPatcherMcp.exe
```

### Register with Claude Desktop

Settings → Developer → Edit Config, then add under `mcpServers`:

```json
{
  "mcpServers": {
    "skyrim-patcher": {
      "command": "C:\\path\\to\\SkyrimPatcherMcp\\bin\\Release\\net8.0\\SkyrimPatcherMcp.exe",
      "env": { "MO2_ROOT": "C:\\path\\to\\your\\MO2" }
    }
  }
}
```

### Smoke test without a client

```
npx @modelcontextprotocol/inspector bin/Release/net8.0/SkyrimPatcherMcp.exe
```

Call `list_profiles` with `mo2Root` set to your MO2 folder — you should see your profiles. Note: when rebuilding, kill running server instances first (`taskkill /IM SkyrimPatcherMcp.exe /F`) — connected clients keep the exe locked.

## Why no VFS

MO2's virtual file system is unreliable for long-running processes, and an MCP server is exactly that. Instead the server parses MO2's own bookkeeping:

- `profiles/<profile>/loadorder.txt` — full plugin order, including force-loaded base masters
- `profiles/<profile>/plugins.txt` — managed plugins; `*` prefix = enabled
- `profiles/<profile>/modlist.txt` — mod folders, highest priority first; `+` enabled, `-` disabled, `*` unmanaged
- `ModOrganizer.ini` — selected profile, game path, optional directory overrides (`@ByteArray(...)` values handled)

Physical file resolution mirrors MO2 priority: `overwrite/` first, then enabled mods in modlist order, then the game `Data` folder. Plugins absent from `plugins.txt` but present in `loadorder.txt` are force-loaded base/CC content and treated as always enabled.

## Tools

| Tool | What it does |
| --- | --- |
| `search_records` | Plain language → FormKey: substring search over editor IDs and in-game names for one record type, with conflict counts |
| `read_record` | Dumps all fields of one record as rendered values — winning version by default, or any plugin's version via `fromPlugin` |
| `list_profiles` | Lists MO2 profiles and which is selected |
| `list_load_order` | Resolved load order with source mod + physical path per plugin. Paged (`offset`/`limit`), filterable (`filter`), `includeDisabled` |
| `get_plugin_header` | Opens one plugin with Mutagen (read-only overlay): author, masters, record count, ESM/ESL flags |
| `list_record_types` | The supported record types, with aliases |
| `get_conflicts` | Override chains for one record type across the whole load order: which plugins touch each record and who wins. Filters: `plugin`, `editorIdFilter`; paged. First call opens every enabled plugin (cached afterwards; `reload` to refresh after MO2 changes) |
| `diff_record` | Field-level diff of one record (by FormKey or editor ID) across its override chain: which fields change, every value transition, who supplies the final value, which overrides are ITMs |
| `compare_records` | Side-by-side diff of two *different* records' winning versions (new item vs reference) — only differing fields by default |
| `create_patch` | Builds a conflict-resolution .esp: forwards each record's winning override, then applies per-field selections from other plugins in the chain ("damage from A, keywords from B") |
| `adapt_record` | Integration/adaptation: copies integrated state from a well-established reference record onto new records of the same type — additive keyword merge (default) and/or wholesale field copies. Reads the reference's winning override, so Synthesis/KID framework outputs are included automatically |
| `set_record_fields` | Direct editing ("type into the xEdit cell"): set fields to explicit values (numbers, text, enums/flags, form links, null) and add/remove keywords by name |
| `find_references` | Reverse lookup: which leveled lists, NPCs, outfits, containers, recipes, or form lists reference a record — "how does this item enter the game world?" |
| `add_to_leveled_lists` | Distribution: adds an item to leveled lists, either explicitly or by mirroring a comparable item's placements (same lists, levels, counts). Additive |
| `get_distribution_rules` | Parses SPID (`*_DISTR.ini`) and KID (`*_KID.ini`) configs across enabled mod folders — the runtime distribution rules invisible to plugin tools. Substring-searchable, paged |
| `disable_plugin_placements` | "Patches out" a spawn mod that other patches require as a master: overrides the winning version of every placement originating in it and sets Initially Disabled. The plugin and its master role stay intact; its spawns never appear |
| `audit_load_order` | Health scan: missing/disabled/out-of-order masters, missing files, parse failures, ESL-flag candidates (header heuristic), full/light slot usage vs the 254 limit |
| `save_load_order_snapshot` | Persists the current load order (names, enabled state, sources, file sizes/timestamps) as JSON in the staging area |
| `compare_load_order_snapshots` | Diffs a snapshot against current state (or another snapshot): added/removed/enabled/source/content changes plus genuine order moves (LIS-based, insertion-tolerant) |

## Safety model

Read tools parse profile files as text and open plugins as memory-mapped binary overlays — nothing is ever written. The five write tools (`create_patch`, `adapt_record`, `set_record_fields`, `add_to_leveled_lists`, `disable_plugin_placements`) follow strict rules:

- **Dry-run by default.** Nothing is written until an explicit `dryRun=false`, and every dry-run response includes a `userReview` digest of the concrete changes for the user to approve.
- **Staging only.** New patches are written to `<MO2 root>\SkyrimPatcherMcp\output\` — never into `mods\`, `overwrite\`, or the game folder. Installing a generated patch is always a manual MO2 step.
- **Your files are never touched.** `plugins.txt`/`modlist.txt`/`loadorder.txt` are never modified; a patch name may not collide with any active plugin; overwriting a staged file requires `overwriteExisting=true` and makes a timestamped backup first.

### Updating previous patches

All write tools accept `updateExisting=true` to revise a patch this server previously created instead of producing a new .esp. Safety rests on a provenance marker: every patch is written with a known header author, and update mode verifies that marker before touching anything — plugins authored by anyone else are refused, preserving the "never modify existing plugins" invariant for all foreign files. The existing patch (installed in the load order, or staged) is loaded fully into memory as the base, new operations apply on top, and the result is written back to wherever the patch lives — in place for installed copies, after a timestamped backup and an overlay-cache invalidation (Windows can't overwrite memory-mapped files). Never update an installed patch while the game is running.

### Agent judgment-call policy

The server pushes a consultation policy to agents at three levels: the MCP server instructions contain a standing "ask the user first" rule for any value reflecting agent inference rather than explicit instruction or verbatim reference copy (armor class, stats, value, slots, balance decisions); each write tool's description repeats the directive at call time; and every dry-run response includes a `userReview` block listing the concrete items to confirm before `dryRun=false`.

## Semantics notes

**Patching** (`create_patch`): per record, the winning override is pulled into the patch via `GetOrAddAsOverride`, then each selected field is copied from its chosen source plugin with a single-field Loqui translation mask (`DeepCopyIn`) — the standard "merge the winners" patch xEdit users build by hand. Field names are exactly those reported by `diff_record`. Masters are emitted in live load-order sequence.

**Adaptation** (`adapt_record`): for integrating new items into keyword-driven modpacks, the reference record's *winning override* is read — by definition the final integrated state, because framework distribution outputs (Synthesis patches, KID-generated plugins, etc.) sit late in the load order and win. Keywords merge additively (the target's own tags survive); fields listed in `fields` are copied wholesale. Multiple targets can adapt from one reference in a single patch. Also check `get_distribution_rules` — if an existing SPID/KID rule already covers the new item, no plugin patch may be needed at all.

**Conflicts**: a "conflict" = a FormKey defined/overridden by 2+ plugins (an override chain), including harmless identical-to-master overrides — use `diff_record` to separate real conflicts from ITMs. The full load order is opened as lazy binary overlays and cached in-process per (root, profile); the first record-scanning call does the real work, subsequent calls reuse it. The cache does not watch the disk — pass `reload=true` after changing anything in MO2.

**Diffing**: `diff_record` reflects over the record's Mutagen getter interface, renders each field to a canonical string (form links as FormKeys, collections truncated with counts, byte blobs as lengths, nested structures recursively), and compares strings. Bookkeeping fields (FormVersion, VersionControl, etc.) are excluded.

**Record types**: a curated set of 23 top-level groups (see `list_record_types`) plus placed NPCs/objects for `disable_plugin_placements`. Cell/worldspace *record* edits (interior lighting, music, water) are not yet supported.

## Pinned versions — read before bumping

- `ModelContextProtocol` **1.3.0** (stable). Hosting pattern: `AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly()`, attribute-based tools (`[McpServerToolType]` / `[McpServerTool]`).
- `Mutagen.Bethesda.Skyrim` **0.53.1**. Mutagen is pre-1.0 and code-generated — API names used here were written against this version. If a build after bumping reports missing members, fix against the installed version's IntelliSense rather than reverting blindly.

## Roadmap

1. Leveled-list merging (bashed-patch-style union across an override chain)
2. Cell/worldspace record edits (lighting, music, water) via Mutagen's contexts API
3. Recipe creation (COBJ) and duplicate-as-new-record for item variants
4. Asset verification (do a record's mesh/texture paths resolve across mod folders?)
5. Optional xEdit shell-out (QuickAutoClean) as a separate, clearly-labeled tool
