using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Startup banner on stderr (stdout is the MCP channel). Lets you confirm the *running* server is
// the binary you just built — MCP servers are long-lived and keep the old assembly until the client
// restarts them, so "I rebuilt but nothing changed" is usually a not-restarted process.
Console.Error.WriteLine(
    $"[SkyrimPatcherMcp] starting — build {System.IO.File.GetLastWriteTime(System.Reflection.Assembly.GetExecutingAssembly().Location):yyyy-MM-dd HH:mm:ss}");

var builder = Host.CreateApplicationBuilder(args);

// stdio transport: stdout is reserved for MCP protocol traffic.
// All logging must go to stderr or the client will choke on the stream.
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services
    .AddMcpServer(options => options.ServerInstructions = """
        Skyrim mod conflict detection and patching for Mod Organizer 2 setups (reads MO2 profiles directly, no VFS).

        Typical workflows:
        - Conflict resolution: search_records -> diff_record (see who overrides what and which fields really change) -> create_patch.
        - Adapting/integrating a NEW item into the modpack (no conflicts involved): search_records to find a comparable, well-integrated item -> read_record on its winning version (that's the final integrated state, including Synthesis/KID framework outputs) -> adapt_record to merge its keywords (additive) and/or copy chosen fields onto the new item.
        - Distribution (making a new item appear in-game): find_references on the comparable item to see how it enters the world -> add_to_leveled_lists with mirrorItem to copy its placements (or explicit lists).
        - Leveled lists (LVLI/LVLN), advanced: read_leveled_list decodes a list (chance-none, flags, entries) and with flatten=true expands nested sublists to the concrete items that can actually drop ('what does this loot list really yield?'). audit_leveled_lists scans the whole load order for empty lists, null/dangling entry references, circular nesting, and runaway depth — the breakages behind silent loot/spawn bugs. create_leveled_list builds a brand-new list (optionally cloned from a reference via mirrorList) and returns its FormKey to distribute through. remove_from_leveled_lists is the inverse of add_to_leveled_lists — it drops an item's entries from lists so it stops being distributed.
        - World-space placements (the hand-placed half of distribution, in CELL/WRLD): find_world_placements shows where a base object is actually placed (cell, worldspace, grid, position) — the coverage find_references lacks. summarize_worldspace_footprint reports what a plugin adds to the world (new references vs overrides, by worldspace). remove_from_world_placements is the targeted analog of disable_plugin_placements: it sets Initially Disabled on one base object's world placements (optionally scoped to a source plugin/worldspace), non-destructively. The first call indexes all cells and is slow on big modlists.
        - Ini-driven distribution: much modpack distribution lives in SPID/KID ini files, not plugins — get_distribution_rules searches them. When integrating an item, check whether a KID rule already covers it (then no keyword patch is needed at all).
        - Crafting recipes (COBJ): use the recipe-aware tools instead of deciphering raw COBJ fields. read_recipe decodes a recipe (output, count, workbench station, ingredients, conditions) and, with forItem, finds the recipe(s) that PRODUCE an item ('how is the iron sword crafted?'). write_recipe creates a new recipe or edits one (it builds the structured ingredients/conditions set_record_fields can't, including perk gates and arbitrary conditions). forward_recipe is recipe-aware conflict resolution (forward the winner, optionally take ingredients/conditions/workbench/output from a chosen plugin). adapt_recipe gives a NEW item a recipe modeled on a comparable item's: it clones every recipe that produces the reference item (e.g. both the forge AND tempering recipes) onto the new item — the recipe-integration analog of adapt_record.
        - compare_records shows what a new item lacks vs a well-integrated one (two different records); diff_record compares versions of ONE record.
        - Maintenance: audit_load_order before/after modlist changes; save_load_order_snapshot before changes, compare_load_order_snapshots after — 'what changed since it last worked?'.
        - 'Patching out' a spawn mod that other patches depend on (can't be disabled): disable_plugin_placements sets Initially Disabled on every placement originating in it — plugin stays, spawns never appear. Resulting patch loads LATE.
        - Direct edits (explicit values, renames, stat tweaks, removing a keyword): set_record_fields. Copy-based tools (adapt_record/create_patch) are for values that exist on another record; set_record_fields is for values the user states.
        - Revising earlier work: pass updateExisting=true to any write tool to load a previously created patch (installed or staged) as the base and layer changes on top — do NOT create '...v2.esp' files. Only works on this server's own patches (header author check).
        - Inspection: search_records -> read_record; get_conflicts for load-order-wide triage.
        Always dry-run write tools first; writes go to a staging folder only.

        Judgment calls — IMPORTANT:
        - If any value you are about to write reflects YOUR OWN inference rather than (a) the user's explicit instruction or (b) a verbatim copy from a reference the user named, ASK THE USER FIRST. Typical judgment calls: switching armor class (Heavy/Light), choosing armor rating, value, weight, damage, enchantments, body slots, which leveled lists to use, any balance decision.
        - The dry-run preview is for the USER, not just for you: present it, point out every judgment call in it, and get explicit approval before re-running with dryRun=false.
        - Copying verbatim from a user-named reference (its keywords, its placements) needs no question; deviating from that reference does.

        Conventions:
        - Records are identified by FormKey ('012EB7:Skyrim.esm') or exact editor ID. FormKeys are unambiguous — prefer them.
        - Record types: see list_record_types (weapon, armor, npc, leveledItem, ...).
        - The first record-scanning call opens the whole load order (can take ~a minute on 3500+ plugin lists); results are cached for the process. Pass reload=true only after the user changes something in MO2.
        - Large outputs are paged (offset/limit) — page rather than requesting limit=0.
        - Nothing here ever modifies existing plugins, mods, or the load order.
        """)
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();
