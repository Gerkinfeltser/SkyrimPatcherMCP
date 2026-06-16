using System.ComponentModel;

namespace SkyrimPatcherMcp.Engine;

// ---------------------------------------------------------------------------
// Constructible Object (COBJ / crafting recipe) data model.
//
// A COBJ is the record behind every "craft at the forge / temper at the wheel /
// cook at the pot" entry. Its shape is non-obvious from the raw fields, which is
// why generic read_record output is hard for an agent to act on. These types give
// the recipe a vocabulary the agent already has: an OUTPUT item produced in some
// COUNT, at a WORKBENCH station, from a list of INGREDIENTS, gated by CONDITIONS.
//
// Field mapping (Mutagen IConstructibleObjectGetter, verified against 0.53.1):
//   CreatedObject       -> output item produced
//   CreatedObjectCount  -> how many are produced
//   WorkbenchKeyword    -> which crafting station (a Keyword, e.g. CraftingSmithingForge)
//   Items               -> ingredients (each ContainerEntry.Item = {Item link, Count})
//   Conditions          -> requirements (perks, item counts, etc.)
// ---------------------------------------------------------------------------

/// <summary>A resolved form reference: its FormKey plus best-effort editor ID and in-game name.</summary>
public sealed record ResolvedRef(string FormKey, string? EditorId, string? Name);

/// <summary>One ingredient line of a recipe as read: what item and how many.</summary>
public sealed record IngredientView(ResolvedRef Item, int Count);

/// <summary>One condition of a recipe as read, decoded into a readable shape.</summary>
public sealed record ConditionView(
    string Function,
    string Operator,
    float Value,
    string? RunOn,
    ResolvedRef? Reference,
    IReadOnlyDictionary<string, string> Parameters,
    IReadOnlyList<string> Flags);

/// <summary>A whole recipe decoded from a COBJ record.</summary>
public sealed record RecipeView(
    string FormKey,
    string? EditorId,
    string DefinedIn,
    string WinningPlugin,
    int OverrideCount,
    ResolvedRef? Output,
    int? OutputCount,
    ResolvedRef? Workbench,
    IReadOnlyList<IngredientView> Ingredients,
    IReadOnlyList<ConditionView> Conditions);

// ---------------------------------------------------------------------------
// Write-side specs (inputs the tools accept).
// ---------------------------------------------------------------------------

/// <summary>One ingredient line to write: an item and a count.</summary>
public sealed class IngredientSpec
{
    [Description("The ingredient item: a FormKey ('05ACE4:Skyrim.esm') or exact editor ID (e.g. 'IngotIron').")]
    public required string Item { get; set; }

    [Description("How many of this ingredient the recipe consumes. Must be >= 1.")]
    public int Count { get; set; } = 1;
}

/// <summary>
/// One condition to write — the full arbitrary condition surface.
/// A condition is "&lt;Function&gt;(parameters) &lt;Operator&gt; &lt;Value&gt;", optionally OR'd
/// with the next one. The common crafting case is HasPerk == 1; GetItemCount, HasKeyword,
/// GetGlobalValue etc. all work the same way.
/// </summary>
public sealed class ConditionSpec
{
    [Description(
        "Condition function name exactly as Skyrim/CK names it, e.g. 'HasPerk', 'GetItemCount', " +
        "'HasKeyword', 'GetGlobalValue', 'GetIsID'. (Maps to Mutagen's <Function>ConditionData type.)")]
    public required string Function { get; set; }

    [Description(
        "Comparison operator: EqualTo (default), NotEqualTo, GreaterThan, GreaterThanOrEqualTo, " +
        "LessThan, LessThanOrEqualTo.")]
    public string Operator { get; set; } = "EqualTo";

    [Description("Right-hand comparison value (a float). For HasPerk this is 1 (=true). Default 1.")]
    public float Value { get; set; } = 1f;

    [Description(
        "Function parameters by name -> value, applied to the condition data. Names match the " +
        "function's data fields (e.g. HasPerk -> {\"Perk\": \"0CB40D:Skyrim.esm\"}; GetItemCount -> " +
        "{\"ItemOrList\": \"<FormKey>\"}; HasKeyword -> {\"Keyword\": \"<FormKey>\"}). Form references " +
        "take a FormKey; numbers/enums/bools take their text. Use read_recipe on a comparable recipe " +
        "to see exact parameter names.")]
    public Dictionary<string, string>? Parameters { get; set; }

    [Description("What the condition runs on: Subject (default), Target, Reference, etc.")]
    public string? RunOn { get; set; }

    [Description("Optional reference object the condition runs against (a FormKey).")]
    public string? Reference { get; set; }

    [Description("OR this condition with the NEXT one in the list (default false = AND).")]
    public bool Or { get; set; }

    [Description("Swap subject and target when evaluating (the CK 'Swap' flag).")]
    public bool SwapSubjectAndTarget { get; set; }
}

/// <summary>Outcome of writing/editing one recipe — what the resulting COBJ contains.</summary>
public sealed record RecipeWritePlan(
    string FormKey,
    string? EditorId,
    bool CreatedNew,
    string? BasedOnPlugin,
    ResolvedRef? Output,
    int? OutputCount,
    ResolvedRef? Workbench,
    IReadOnlyList<IngredientView> Ingredients,
    IReadOnlyList<ConditionView> Conditions,
    IReadOnlyList<string> Notes);
