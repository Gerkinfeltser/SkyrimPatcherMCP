using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyrimPatcherMcp.Engine;

/// <param name="Name">Canonical name exposed to users.</param>
/// <param name="Aliases">Accepted alternative spellings (incl. xEdit signatures).</param>
/// <param name="Records">Enumerates that top-level group on a mod getter.</param>
/// <param name="GetterInterface">The Mutagen getter interface — drives reflection-based field diffing.</param>
/// <param name="TranslationMaskType">Loqui translation mask type — drives selective field copying.</param>
/// <param name="GetOrAddAsOverride">Pulls a record into a patch mod as an override (typed dispatch).</param>
/// <param name="DeepCopyIn">Copies masked fields from a source getter onto a settable record (typed dispatch).</param>
public sealed record RecordKind(
    string Name,
    string[] Aliases,
    Func<ISkyrimModGetter, IEnumerable<IMajorRecordGetter>> Records,
    Type GetterInterface,
    Type TranslationMaskType,
    Func<ISkyrimMod, IMajorRecordGetter, IMajorRecord> GetOrAddAsOverride,
    Action<IMajorRecord, IMajorRecordGetter, object?> DeepCopyIn);

/// <summary>
/// Curated set of the top-level record groups modders actually patch.
/// Cell/worldspace records are deliberately excluded (they need deep traversal).
/// </summary>
public static class RecordTypeRegistry
{
    public static readonly IReadOnlyList<RecordKind> All =
    [
        new("Weapon", ["weapons", "weap"],
            m => m.Weapons, typeof(IWeaponGetter), typeof(Weapon.TranslationMask),
            (mod, r) => mod.Weapons.GetOrAddAsOverride((IWeaponGetter)r),
            (t, s, m) => ((Weapon)t).DeepCopyIn((IWeaponGetter)s, (Weapon.TranslationMask?)m)),
        new("Armor", ["armors", "armo"],
            m => m.Armors, typeof(IArmorGetter), typeof(Armor.TranslationMask),
            (mod, r) => mod.Armors.GetOrAddAsOverride((IArmorGetter)r),
            (t, s, m) => ((Armor)t).DeepCopyIn((IArmorGetter)s, (Armor.TranslationMask?)m)),
        new("Npc", ["npcs", "actor", "actors", "npc_"],
            m => m.Npcs, typeof(INpcGetter), typeof(Npc.TranslationMask),
            (mod, r) => mod.Npcs.GetOrAddAsOverride((INpcGetter)r),
            (t, s, m) => ((Npc)t).DeepCopyIn((INpcGetter)s, (Npc.TranslationMask?)m)),
        new("Race", ["races"],
            m => m.Races, typeof(IRaceGetter), typeof(Race.TranslationMask),
            (mod, r) => mod.Races.GetOrAddAsOverride((IRaceGetter)r),
            (t, s, m) => ((Race)t).DeepCopyIn((IRaceGetter)s, (Race.TranslationMask?)m)),
        new("Spell", ["spells", "spel"],
            m => m.Spells, typeof(ISpellGetter), typeof(Spell.TranslationMask),
            (mod, r) => mod.Spells.GetOrAddAsOverride((ISpellGetter)r),
            (t, s, m) => ((Spell)t).DeepCopyIn((ISpellGetter)s, (Spell.TranslationMask?)m)),
        new("Perk", ["perks"],
            m => m.Perks, typeof(IPerkGetter), typeof(Perk.TranslationMask),
            (mod, r) => mod.Perks.GetOrAddAsOverride((IPerkGetter)r),
            (t, s, m) => ((Perk)t).DeepCopyIn((IPerkGetter)s, (Perk.TranslationMask?)m)),
        new("Book", ["books"],
            m => m.Books, typeof(IBookGetter), typeof(Book.TranslationMask),
            (mod, r) => mod.Books.GetOrAddAsOverride((IBookGetter)r),
            (t, s, m) => ((Book)t).DeepCopyIn((IBookGetter)s, (Book.TranslationMask?)m)),
        new("Ingestible", ["potion", "potions", "alch", "ingestibles"],
            m => m.Ingestibles, typeof(IIngestibleGetter), typeof(Ingestible.TranslationMask),
            (mod, r) => mod.Ingestibles.GetOrAddAsOverride((IIngestibleGetter)r),
            (t, s, m) => ((Ingestible)t).DeepCopyIn((IIngestibleGetter)s, (Ingestible.TranslationMask?)m)),
        new("Ingredient", ["ingredients", "ingr"],
            m => m.Ingredients, typeof(IIngredientGetter), typeof(Ingredient.TranslationMask),
            (mod, r) => mod.Ingredients.GetOrAddAsOverride((IIngredientGetter)r),
            (t, s, m) => ((Ingredient)t).DeepCopyIn((IIngredientGetter)s, (Ingredient.TranslationMask?)m)),
        new("MiscItem", ["misc", "miscitems"],
            m => m.MiscItems, typeof(IMiscItemGetter), typeof(MiscItem.TranslationMask),
            (mod, r) => mod.MiscItems.GetOrAddAsOverride((IMiscItemGetter)r),
            (t, s, m) => ((MiscItem)t).DeepCopyIn((IMiscItemGetter)s, (MiscItem.TranslationMask?)m)),
        new("Ammunition", ["ammo", "ammunitions"],
            m => m.Ammunitions, typeof(IAmmunitionGetter), typeof(Ammunition.TranslationMask),
            (mod, r) => mod.Ammunitions.GetOrAddAsOverride((IAmmunitionGetter)r),
            (t, s, m) => ((Ammunition)t).DeepCopyIn((IAmmunitionGetter)s, (Ammunition.TranslationMask?)m)),
        new("Container", ["containers", "cont"],
            m => m.Containers, typeof(IContainerGetter), typeof(Container.TranslationMask),
            (mod, r) => mod.Containers.GetOrAddAsOverride((IContainerGetter)r),
            (t, s, m) => ((Container)t).DeepCopyIn((IContainerGetter)s, (Container.TranslationMask?)m)),
        new("Faction", ["factions", "fact"],
            m => m.Factions, typeof(IFactionGetter), typeof(Faction.TranslationMask),
            (mod, r) => mod.Factions.GetOrAddAsOverride((IFactionGetter)r),
            (t, s, m) => ((Faction)t).DeepCopyIn((IFactionGetter)s, (Faction.TranslationMask?)m)),
        new("Keyword", ["keywords", "kywd"],
            m => m.Keywords, typeof(IKeywordGetter), typeof(Keyword.TranslationMask),
            (mod, r) => mod.Keywords.GetOrAddAsOverride((IKeywordGetter)r),
            (t, s, m) => ((Keyword)t).DeepCopyIn((IKeywordGetter)s, (Keyword.TranslationMask?)m)),
        new("LeveledItem", ["leveledlist", "leveledlists", "lvli", "leveleditems"],
            m => m.LeveledItems, typeof(ILeveledItemGetter), typeof(LeveledItem.TranslationMask),
            (mod, r) => mod.LeveledItems.GetOrAddAsOverride((ILeveledItemGetter)r),
            (t, s, m) => ((LeveledItem)t).DeepCopyIn((ILeveledItemGetter)s, (LeveledItem.TranslationMask?)m)),
        new("LeveledNpc", ["lvln", "levelednpcs"],
            m => m.LeveledNpcs, typeof(ILeveledNpcGetter), typeof(LeveledNpc.TranslationMask),
            (mod, r) => mod.LeveledNpcs.GetOrAddAsOverride((ILeveledNpcGetter)r),
            (t, s, m) => ((LeveledNpc)t).DeepCopyIn((ILeveledNpcGetter)s, (LeveledNpc.TranslationMask?)m)),
        new("MagicEffect", ["mgef", "magiceffects"],
            m => m.MagicEffects, typeof(IMagicEffectGetter), typeof(MagicEffect.TranslationMask),
            (mod, r) => mod.MagicEffects.GetOrAddAsOverride((IMagicEffectGetter)r),
            (t, s, m) => ((MagicEffect)t).DeepCopyIn((IMagicEffectGetter)s, (MagicEffect.TranslationMask?)m)),
        new("ObjectEffect", ["enchantment", "enchantments", "ench", "objecteffects"],
            m => m.ObjectEffects, typeof(IObjectEffectGetter), typeof(ObjectEffect.TranslationMask),
            (mod, r) => mod.ObjectEffects.GetOrAddAsOverride((IObjectEffectGetter)r),
            (t, s, m) => ((ObjectEffect)t).DeepCopyIn((IObjectEffectGetter)s, (ObjectEffect.TranslationMask?)m)),
        new("Quest", ["quests", "qust"],
            m => m.Quests, typeof(IQuestGetter), typeof(Quest.TranslationMask),
            (mod, r) => mod.Quests.GetOrAddAsOverride((IQuestGetter)r),
            (t, s, m) => ((Quest)t).DeepCopyIn((IQuestGetter)s, (Quest.TranslationMask?)m)),
        new("Light", ["lights", "ligh"],
            m => m.Lights, typeof(ILightGetter), typeof(Light.TranslationMask),
            (mod, r) => mod.Lights.GetOrAddAsOverride((ILightGetter)r),
            (t, s, m) => ((Light)t).DeepCopyIn((ILightGetter)s, (Light.TranslationMask?)m)),
        new("Outfit", ["outfits", "otft"],
            m => m.Outfits, typeof(IOutfitGetter), typeof(Outfit.TranslationMask),
            (mod, r) => mod.Outfits.GetOrAddAsOverride((IOutfitGetter)r),
            (t, s, m) => ((Outfit)t).DeepCopyIn((IOutfitGetter)s, (Outfit.TranslationMask?)m)),
        new("ConstructibleObject", ["cobj", "recipe", "recipes", "constructibleobjects"],
            m => m.ConstructibleObjects, typeof(IConstructibleObjectGetter), typeof(ConstructibleObject.TranslationMask),
            (mod, r) => mod.ConstructibleObjects.GetOrAddAsOverride((IConstructibleObjectGetter)r),
            (t, s, m) => ((ConstructibleObject)t).DeepCopyIn((IConstructibleObjectGetter)s, (ConstructibleObject.TranslationMask?)m)),
        new("FormList", ["flst", "formlists"],
            m => m.FormLists, typeof(IFormListGetter), typeof(FormList.TranslationMask),
            (mod, r) => mod.FormLists.GetOrAddAsOverride((IFormListGetter)r),
            (t, s, m) => ((FormList)t).DeepCopyIn((IFormListGetter)s, (FormList.TranslationMask?)m)),
    ];

    private static readonly Dictionary<string, RecordKind> Lookup = BuildLookup();

    private static Dictionary<string, RecordKind> BuildLookup()
    {
        var lookup = new Dictionary<string, RecordKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var kind in All)
        {
            lookup[kind.Name] = kind;
            foreach (var alias in kind.Aliases) lookup[alias] = kind;
        }

        return lookup;
    }

    public static RecordKind Resolve(string input)
    {
        if (Lookup.TryGetValue(input.Trim(), out var kind)) return kind;

        throw new ToolInputException("unknown_record_type",
            $"Unknown record type '{input}'. Supported: " +
            string.Join(", ", All.Select(k => k.Name)) + ". See list_record_types for aliases.");
    }
}
