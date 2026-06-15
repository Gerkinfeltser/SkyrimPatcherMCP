// Exercises the REAL PatchBuilder.BuildAdaptation: builds two mods, round-trips them through binary
// overlays (the same read path the server uses), and copies several field sets from a reference
// armor onto a target armor. Proves the field-copy path end to end without the live modlist.
using System.Runtime.Loader;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;

// Satisfy Mutagen's hard reference to System.Text.Encoding.CodePages v9 with the runtime's v8 copy.
AssemblyLoadContext.Default.Resolving += (c, n) =>
{
    if (n.Name != "System.Text.Encoding.CodePages") return null;
    var root = Environment.GetEnvironmentVariable("DOTNET_ROOT")!;
    var dll = Directory.GetFiles(Path.Combine(root, "shared", "Microsoft.NETCore.App"),
        "System.Text.Encoding.CodePages.dll", SearchOption.AllDirectories)[0];
    return c.LoadFromAssemblyPath(dll);
};

var dir = Path.Combine(Path.GetTempPath(), "spm-harness");
Directory.CreateDirectory(dir);

var master = new SkyrimMod(ModKey.FromNameAndExtension("Master.esp"), SkyrimRelease.SkyrimSE);
var kw1 = new Keyword(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "REQ_KW_A" };
var kw2 = new Keyword(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "REQ_KW_B" };
master.Keywords.Add(kw1); master.Keywords.Add(kw2);
var src = new Armor(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "REQ_Light_Forsworn_Head" };
src.ArmorRating = 25f; src.Value = 100; src.Weight = 5f;
src.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.LightArmor, FirstPersonFlags = BipedObjectFlag.Hair | BipedObjectFlag.Circlet };
src.ObjectBounds = new ObjectBounds { First = new P3Int16(-7, -7, -7), Second = new P3Int16(7, 7, 7) };
src.Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>>
{
    new FormLink<IKeywordGetter>(kw1.FormKey),
    new FormLink<IKeywordGetter>(kw2.FormKey),
};
master.Armors.Add(src);
Write(master, Path.Combine(dir, "Master.esp"));

var newer = new SkyrimMod(ModKey.FromNameAndExtension("New.esp"), SkyrimRelease.SkyrimSE);
var tgt = new Armor(newer.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "AxarraHead" };
tgt.ArmorRating = 1f; tgt.Value = 1;
tgt.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor };
newer.Armors.Add(tgt);
Write(newer, Path.Combine(dir, "New.esp"));

var mO = SkyrimMod.CreateFromBinaryOverlay(new ModPath(Path.Combine(dir, "Master.esp")), SkyrimRelease.SkyrimSE);
var nO = SkyrimMod.CreateFromBinaryOverlay(new ModPath(Path.Combine(dir, "New.esp")), SkyrimRelease.SkyrimSE);
var lo = new SkyrimPatcherMcp.Engine.LoadedLoadOrder
{
    ProfileName = "harness",
    LoadErrors = Array.Empty<string>(),
    Plugins = new[]
    {
        new SkyrimPatcherMcp.Engine.LoadedPlugin { Entry = new SkyrimPatcherMcp.Mo2.PluginEntry { Index = 0, FileName = "Master.esp", Enabled = true, ManagedByMo2 = true }, Mod = mO },
        new SkyrimPatcherMcp.Engine.LoadedPlugin { Entry = new SkyrimPatcherMcp.Mo2.PluginEntry { Index = 1, FileName = "New.esp", Enabled = true, ManagedByMo2 = true }, Mod = nO },
    },
};

var kind = SkyrimPatcherMcp.Engine.RecordTypeRegistry.Resolve("armor");
var cases = new[]
{
    new[] { "ArmorRating" }, new[] { "Keywords" }, new[] { "BodyTemplate" }, new[] { "ObjectBounds" },
    new[] { "Keywords", "BodyTemplate", "ArmorRating", "Value", "Weight", "PickUpSound", "PutDownSound", "ObjectBounds" },
    null,
};
foreach (var fields in cases)
{
    var baseMod = new SkyrimMod(ModKey.FromNameAndExtension("Patch.esp"), SkyrimRelease.SkyrimSE);
    var label = fields is null ? "(keyword-merge only)" : string.Join(",", fields);
    try
    {
        var plan = SkyrimPatcherMcp.Engine.PatchBuilder.BuildAdaptation(lo, kind, src.FormKey.ToString(), new[] { tgt.FormKey.ToString() }, fields, true, baseMod);
        var r = plan[0];
        Console.WriteLine($"[OK]    {label}: copied [{string.Join("; ", r.CopiedFields.Select(f => f.Field + "=" + f.ResultingValue))}] +{r.AddedKeywords.Count}kw");
    }
    catch (Exception ex)
    {
        while (ex is System.Reflection.TargetInvocationException or TypeInitializationException && ex.InnerException is { } i) ex = i;
        Console.WriteLine($"[THROW] {label}: {ex.GetType().Name}: {ex.Message}");
    }
}

static void Write(SkyrimMod m, string path) => m.BeginWrite
    .ToPath(path)
    .WithLoadOrder(ModKey.FromNameAndExtension("Master.esp"), ModKey.FromNameAndExtension("New.esp"))
    .WithNoDataFolder()
    .Write();
