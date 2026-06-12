# Skyrim Patcher MCP

MCP server for plain-language Skyrim load-order analysis, conflict patching, and modpack integration, built on [Mutagen](https://github.com/Mutagen-Modding/Mutagen) (assembly/namespace: `SkyrimPatcherMcp`; formerly `SkyrimModdingMcp` — patches stamped with the old author marker remain updatable). It reads a Mod Organizer 2 profile directly (no VFS) and exposes 19 tools covering inspection, conflict detection, field-level diffing, patch creation/updating, item adaptation and distribution, SPID/KID configs, and load-order health.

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
| `search_records` | Plain language → FormKey: substring search over editor IDs and in-game names for one record type, with conflict counts |
| `read_record` | Dumps all fields of one record as rendered values — winning version by default, or any plugin's version via `fromPlugin` |
| `list_profiles` | Lists MO2 profiles and which is selected |
| `list_load_order` | Resolved load order with source mod + physical path per plugin. Paged (`offset`/`limit`, default 200), filterable (`filter`), `includeDisabled` |
| `get_plugin_header` | Opens one plugin with Mutagen (read-only overlay): author, masters, record count, ESM/ESL flags. Proves the Mutagen pipeline end-to-end |
| `list_record_types` | Record types `get_conflicts` understands, with aliases |
| `get_conflicts` | Override chains for one record type across the whole load order: which plugins touch each record and who wins. Filters: `plugin`, `editorIdFilter`; paged. First call opens every enabled plugin (cached afterwards; `reload` to refresh after MO2 changes) |
| `diff_record` | Field-level diff of one record (by FormKey or editor ID) across its override chain: which fields change, every value transition, who supplies the final value, which overrides are ITMs |
| `create_patch` | Builds a conflict-resolution .esp: forwards each record's winning override, then applies per-field selections from other plugins in the chain. Dry-run by default; writes only to a staging folder |
| `adapt_record` | Integration/adaptation: copies integrated state from a well-established reference record onto new records of the same type — additive keyword merge (default) and/or wholesale field copies. Reads the reference's winning override, so Synthesis/KID framework outputs are included automatically |
| `find_references` | Reverse lookup: which leveled lists, NPCs, outfits, containers, recipes, or form lists reference a record — "how does this item enter the game world?" |
| `add_to_leveled_lists` | Distribution: adds an item to leveled lists, either explicitly or by mirroring a comparable item's placements (same lists, levels, counts). Additive, dry-run by default, staging folder only |
| `get_distribution_rules` | Parses SPID (`*_DISTR.ini`) and KID (`*_KID.ini`) configs across enabled mod folders — the runtime distribution rules invisible to plugin tools. Substring-searchable, paged |
| `compare_records` | Side-by-side diff of two *different* records' winning versions (new item vs reference) — only differing fields by default |
| `audit_load_order` | Health scan: missing/disabled/out-of-order masters, missing files, parse failures, ESL-flag candidates (header heuristic), full/light slot usage vs the 254 limit |
| `save_load_order_snapshot` | Persists the current load order (names, enabled state, sources, file sizes/timestamps) as JSON in the staging area |
| `compare_load_order_snapshots` | Diffs a snapshot against current state (or another snapshot): added/removed/enabled/source/content changes plus genuine order moves (LIS-based, insertion-tolerant) |
| `disable_plugin_placements` | "Patches out" a spawn mod that other patches require as a master: overrides the winning version of every placement originating in it (placed NPCs and/or objects, via Mutagen's contexts API + link cache) and sets Initially Disabled. Plugin and master role stay intact; spawns never appear |
| `set_record_fields` | Direct editing ("type into the xEdit cell"): set fields to explicit values (numbers, text, enums/flags, form links, null) and add/remove keywords by name. The subtractive counterpart to the copy-based write tools |

All tools take optional `mo2Root` / `profile` parameters. `mo2Root` resolution order: explicit parameter → `MO2_ROOT` environment variable → auto-detect by walking up from the server executable until a folder containing `ModOrganizer.ini` is found (works when this project lives inside the MO2 folder, as it does for Lorerim). `profile` defaults to MO2's selected profile.

## Build & run

Requires the .NET 8 SDK (or newer).

```
cd SkyrimPatcherMcp
dotnet build
```

Register with Claude Code (or any MCP client) as a stdio server:

```json
{
  "mcpServers": {
    "skyrim-patcher": {
      "command": "dotnet",
      "args": ["run", "--project", "C:\\Modding\\Lorerim\\SkyrimPatcherMcp"],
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

## Updating previous patches

All five write tools accept `updateExisting=true` to revise a patch this server previously created, instead of producing a new .esp. Safety rests on a provenance marker: every patch is written with header author `SkyrimPatcherMcp`, and update mode verifies that marker before touching anything — plugins authored by anyone else are refused, preserving the "never modify existing plugins" invariant for all foreign files. The existing patch (found installed in the load order, or in the staging folder) is loaded fully into memory as the base, new operations apply on top (`GetOrAddAsOverride` revises records already in the patch), and the result is written back to wherever the patch lives — in place for installed copies, after a timestamped backup and an overlay-cache invalidation (Windows can't overwrite memory-mapped files; the next tool call reloads the load order). Never update an installed patch while the game is running.

## Agent judgment-call policy

The server pushes a consultation policy to agents at three levels: the MCP server instructions contain a standing "ask the user first" rule for any value reflecting agent inference rather than explicit instruction or verbatim reference copy (armor class, stats, value, slots, balance decisions); each write tool's description repeats the directive at call time; and every dry-run response includes a `userReview` block listing the concrete items to confirm, with an instruction to present them to the user before `dryRun=false`. A protocol-level hard gate (MCP elicitation dialog on every write) is possible as a future hardening step if instruction-level steering proves insufficient.

## Safety

Read tools parse profile files as text and open plugins as memory-mapped binary overlays — nothing is ever written. `create_patch`, the only write tool, follows strict rules: dry-run by default (explicit `dryRun=false` required to write anything); output goes to `SkyrimPatcherMcp\output\` (staging), never into `mods\`, `overwrite\`, or the game folder; `plugins.txt`/`modlist.txt`/`loadorder.txt` are never modified; the patch name must not collide with any active plugin; re-staging an existing file requires `overwriteExisting=true` and makes a timestamped backup first. Using a generated patch is always a manual MO2 install step.

### Adaptation semantics (`adapt_record`)

For integrating new items into keyword-driven modpacks: the reference record's *winning override* is read — by definition the final integrated state, because framework distribution outputs (Synthesis patches, KID-generated plugins, etc.) sit late in the load order and win. Targets get a new override in the patch; keywords merge additively (target's own tags survive, reference's are appended, duplicates skipped), while any field listed in `fields` is copied wholesale via translation mask. Multiple targets can adapt from one reference in a single patch (e.g. a whole armor set). Keyword merging requires a keyword-bearing record type (weapon, armor, npc, etc.) — the tool errors clearly otherwise.

### Patch semantics

Per record: the winning override is pulled into the patch via `GetOrAddAsOverride`, then each selected field is copied from its chosen source plugin with a single-field Loqui translation mask (`DeepCopyIn`) — the standard "merge the winners" patch xEdit users build by hand. Field names are exactly those reported by `diff_record`. Masters are emitted in live load-order sequence (`BeginWrite...WithLoadOrder`); if Mutagen 0.53.1 has drifted on that fluent API, `PatchTools.cs` is the file to adjust (alternative: `WriteToBinary` with `BinaryWriteParameters.MastersListOrdering`).

## Conflict detection notes

- A "conflict" here = a FormKey defined/overridden by 2+ plugins (an override chain). That includes identical-to-master overrides (harmless ITMs); field-level diffing to separate real conflicts from ITMs is the next slice.
- The full load order is opened as lazy binary overlays and cached in-process per (root, profile). First `get_conflicts` call on a 3500-plugin list does the real work; subsequent calls (any record type) reuse the open overlays. The cache does not watch the disk — pass `reload=true` after changing anything in MO2.
- Supported record types are a curated set of top-level groups (see `list_record_types`). Cell/worldspace conflicts are deliberately out of scope for now — they need deep-record traversal.

## Diffing semantics

`diff_record` reflects over the record's Mutagen getter interface, renders each field to a canonical string (form links as FormKeys, collections truncated with counts, byte blobs as lengths, nested structures recursively), and compares strings. Bookkeeping fields (FormVersion, VersionControl, etc.) are excluded. An override that changes no rendered field is reported as identical (ITM-like). This is deliberately generic v1 — per-record-type Loqui equality masks can replace it for record types where output proves noisy.

## Next steps

1. Round-trip `create_patch`: dry-run a 1-record patch from `diff_record` output, then write it, install manually in MO2, and verify the result in xEdit (record forwarded, masters correct, selected fields applied).
2. `get_conflicts(onlyRealConflicts: true)` — run the differ across conflicting records to filter out pure-ITM chains (needs perf care at 3500 plugins).
3. Multi-record convenience: "patch everything that conflicts between mod A and mod B" (compose get_conflicts + diff + create_patch).
4. Optional xEdit shell-out (QuickAutoClean) as a separate, clearly-labeled tool.
