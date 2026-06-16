// Exercises the REAL LeveledListEngine and WorldspaceEngine against synthetic mods round-tripped
// through binary overlays (the same read path the server uses). Builds a master with nested leveled
// lists (a sublist, an empty list, a dangling reference, a circular pair) and placed references in
// both an interior cell and an exterior worldspace cell, then asserts decode / flatten / audit and
// the placement traversal behave. Proves the leveled-list + worldspace logic end to end without the
// live modlist. Run via dev/run-leveled-test.sh.
using System.Runtime.Loader;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyrimPatcherMcp.Engine;
using SkyrimPatcherMcp.Mo2;

// Satisfy Mutagen's hard reference to System.Text.Encoding.CodePages v9 with the runtime's v8 copy.
AssemblyLoadContext.Default.Resolving += (c, n) =>
{
    if (n.Name != "System.Text.Encoding.CodePages") return null;
    var root = Environment.GetEnvironmentVariable("DOTNET_ROOT")!;
    var dll = Directory.GetFiles(Path.Combine(root, "shared", "Microsoft.NETCore.App"),
        "System.Text.Encoding.CodePages.dll", SearchOption.AllDirectories)[0];
    return c.LoadFromAssemblyPath(dll);
};

var dir = Path.Combine(Path.GetTempPath(), "llh-data");
Directory.CreateDirectory(dir);
var rel = SkyrimRelease.SkyrimSE;
var m = new SkyrimMod(ModKey.FromNameAndExtension("Master.esp"), rel);

// Items.
var itemA = new Weapon(m.GetNextFormKey(), rel) { EditorID = "ItemA" }; m.Weapons.Add(itemA);
var itemB = new Weapon(m.GetNextFormKey(), rel) { EditorID = "ItemB" }; m.Weapons.Add(itemB);

LeveledItem LL(string ed)
{
    var l = new LeveledItem(m.GetNextFormKey(), rel) { EditorID = ed, Entries = new ExtendedList<LeveledItemEntry>() };
    m.LeveledItems.Add(l);
    return l;
}

void Add(LeveledItem l, FormKey r, short lvl = 1, short cnt = 1)
{
    var e = new LeveledItemEntry { Data = new LeveledItemEntryData { Level = lvl, Count = cnt } };
    e.Data!.Reference.SetTo(r);
    l.Entries!.Add(e);
}

var sub = LL("LItemSub"); Add(sub, itemA.FormKey, 2);
var top = LL("LItemTop"); Add(top, sub.FormKey); Add(top, itemB.FormKey, 5);
Add(top, FormKey.Factory("ABCDEF:Master.esp")); // dangling reference
LL("LItemEmpty");                                // empty list
var c1 = LL("LItemC1"); var c2 = LL("LItemC2"); Add(c1, c2.FormKey); Add(c2, c1.FormKey); // circular

// A static placed in both an interior cell and an exterior worldspace cell.
var stat = new Static(m.GetNextFormKey(), rel) { EditorID = "MyStatic" }; m.Statics.Add(stat);

PlacedObject PO(string ed, float x, float y, float z)
{
    var p = new PlacedObject(m.GetNextFormKey(), rel) { EditorID = ed, Placement = new Placement { Position = new P3Float(x, y, z) } };
    p.Base.SetTo(stat.FormKey);
    return p;
}

var interior = new Cell(m.GetNextFormKey(), rel) { EditorID = "MyInteriorCell", Flags = Cell.Flag.IsInteriorCell };
interior.Persistent.Add(PO("PO_Interior", 1, 2, 3));
var iSub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
iSub.Cells.Add(interior);
var iBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
iBlock.SubBlocks.Add(iSub);
m.Cells.Records.Add(iBlock);

var extCell = new Cell(m.GetNextFormKey(), rel) { EditorID = "TamrielExtCell", Grid = new CellGrid { Point = new P2Int(5, -3) } };
extCell.Temporary.Add(PO("PO_Exterior", 100, 200, 300));
var wsSub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
wsSub.Items.Add(extCell);
var wsBlock = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
wsBlock.Items.Add(wsSub);
var ws = new Worldspace(m.GetNextFormKey(), rel) { EditorID = "Tamriel" };
ws.SubCells.Add(wsBlock);
m.Worldspaces.Add(ws);

var path = Path.Combine(dir, "Master.esp");
m.BeginWrite.ToPath(path).WithLoadOrder(ModKey.FromNameAndExtension("Master.esp")).WithNoDataFolder().Write();

var overlay = SkyrimMod.CreateFromBinaryOverlay(new ModPath(path), rel);
var lo = new LoadedLoadOrder
{
    ProfileName = "harness",
    LoadErrors = Array.Empty<string>(),
    Plugins = new[]
    {
        new LoadedPlugin
        {
            Entry = new PluginEntry { Index = 0, FileName = "Master.esp", Enabled = true, ManagedByMo2 = true },
            Mod = overlay,
        },
    },
};

var pass = 0;
var fail = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine((ok ? "[PASS] " : "[FAIL] ") + name + (detail.Length > 0 ? " :: " + detail : ""));
    if (ok) pass++; else fail++;
}

// --- Decode ---
var topOverlay = overlay.LeveledItems.First(l => l.EditorID == "LItemTop");
var view = LeveledListEngine.Decode(lo, topOverlay, "Master.esp", "Master.esp", 1);
Check("decode entry count == 3", view.EntryCount == 3, view.EntryCount.ToString());
Check("sub entry flagged isSublist", view.Entries.FirstOrDefault(e => e.Reference.EditorId == "LItemSub") is { IsSublist: true });
Check("ItemB entry not sublist, level 5", view.Entries.FirstOrDefault(e => e.Reference.EditorId == "ItemB") is { IsSublist: false, Level: 5 });

// --- Flatten ---
var leaves = LeveledListEngine.Flatten(lo, topOverlay);
var leafIds = leaves.Select(l => l.Item.EditorId).ToList();
Check("flatten reaches ItemA via sub", leafIds.Contains("ItemA"));
Check("flatten reaches ItemB", leafIds.Contains("ItemB"));
var aLeaf = leaves.First(l => l.Item.EditorId == "ItemA");
Check("ItemA minLevel max(parent,2)=2", aLeaf.MinLevel == 2, aLeaf.MinLevel.ToString());
Check("flatten path shows sublist", aLeaf.Path.Contains("LItemSub"), aLeaf.Path);

// --- Audit ---
var findings = LeveledListEngine.Audit(lo, maxDepth: 10);
Check("audit finds empty list", findings.Any(f => f.Issue == "empty" && f.EditorId == "LItemEmpty"));
Check("audit finds dangling ref on LItemTop", findings.Any(f => f.Issue == "dangling_reference" && f.EditorId == "LItemTop"));
Check("audit finds circular nesting", findings.Any(f => f.Issue == "circular_nesting"));

// --- Worldspace ---
var hits = WorldspaceEngine.WinningPlacements(lo, includeObjects: true, includeNpcs: true, baseFilter: stat.FormKey);
Check("two placements of MyStatic", hits.Count == 2, hits.Count.ToString());
var interiorHit = hits.FirstOrDefault(h => h.Location.Interior);
Check("interior placement found", interiorHit is not null && interiorHit.Location.CellEditorId == "MyInteriorCell");
Check("interior has position (1,2,3)", interiorHit?.Position is { } p1 && p1.X == 1 && p1.Y == 2 && p1.Z == 3);
var extHit = hits.FirstOrDefault(h => !h.Location.Interior);
Check("exterior in Tamriel worldspace", extHit?.Location.WorldspaceEditorId == "Tamriel", extHit?.Location.WorldspaceEditorId ?? "null");
Check("exterior grid (5,-3)", extHit?.Location.GridX == 5 && extHit?.Location.GridY == -3, $"{extHit?.Location.GridX},{extHit?.Location.GridY}");
Check("worldspace filter -> 1 hit", WorldspaceEngine.WinningPlacements(lo, true, true, stat.FormKey, "Tamriel").Count == 1);

Console.WriteLine($"\n==== {pass} passed, {fail} failed ====");
Environment.Exit(fail == 0 ? 0 : 1);
