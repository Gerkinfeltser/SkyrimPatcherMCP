using System.Reflection;
using System.Runtime.CompilerServices;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;

namespace SkyrimPatcherMcp.Engine;

/// <summary>
/// COBJ (crafting recipe) intelligence: decodes ConstructibleObject records into a
/// recipe-shaped view, finds the recipe(s) that produce a given item, and builds or
/// edits recipes in a patch — including constructing arbitrary conditions.
///
/// This is the "deciphering COBJ" work centralised so an agent never has to. The raw
/// field layout (Items/Conditions/CreatedObject/WorkbenchKeyword) and the typed
/// per-function condition-data classes are dealt with here once.
/// </summary>
public static class RecipeEngine
{
    private const string ReleaseHardcode = nameof(SkyrimRelease.SkyrimSE);

    // Condition-data bookkeeping fields that are never useful as recipe "parameters".
    private static readonly HashSet<string> SkipConditionParams = new(StringComparer.Ordinal)
    {
        "Reference", "RunOnType", "RunOnTypeIndex", "UseAliases", "UsePackageData", "Function",
        "FirstUnusedStringParameter", "SecondUnusedStringParameter", "SecondUnusedIntParameter",
    };

    // One immutable link cache per load order, for best-effort FormKey -> name/editorID.
    private static readonly ConditionalWeakTable<LoadedLoadOrder, ILinkCache> CacheTable = new();

    private static ILinkCache LinkCache(LoadedLoadOrder loadOrder) =>
        CacheTable.GetValue(loadOrder, lo =>
            lo.Plugins.Select(p => p.Mod).ToImmutableLinkCache());

    // ---------------------------------------------------------------------
    // Resolution
    // ---------------------------------------------------------------------

    /// <summary>FormKey -> a resolved reference (editor ID + in-game name), best effort.</summary>
    public static ResolvedRef Resolve(LoadedLoadOrder loadOrder, FormKey key)
    {
        if (key.IsNull) return new ResolvedRef(key.ToString(), null, null);
        try
        {
            // Typed-by-broad-interface resolve: works for any record type while avoiding the
            // obsolete untyped overload (CS0618). ISkyrimMajorRecordGetter covers everything.
            if (LinkCache(loadOrder).TryResolve<ISkyrimMajorRecordGetter>(key, out var rec))
            {
                return new ResolvedRef(key.ToString(), rec.EditorID, GetName(rec));
            }
        }
        catch
        {
            // Resolution is a nicety; a malformed link must never break a read.
        }

        return new ResolvedRef(key.ToString(), null, null);
    }

    private static ResolvedRef? ResolveNullable(LoadedLoadOrder loadOrder, FormKey key) =>
        key.IsNull ? null : Resolve(loadOrder, key);

    private static string? GetName(IMajorRecordGetter record)
    {
        try
        {
            return record switch
            {
                Mutagen.Bethesda.Plugins.Aspects.ITranslatedNamedGetter t => t.Name?.String,
                Mutagen.Bethesda.Plugins.Aspects.INamedGetter n => n.Name,
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Turns a FormKey string or an exact editor ID into a FormKey, resolving editor IDs
    /// across the whole load order (any record type). Used for items, keywords and perks
    /// where the caller shouldn't have to know the record's type up front.
    /// </summary>
    public static FormKey ResolveAnyFormKey(LoadedLoadOrder loadOrder, string identifier)
    {
        if (FormKey.TryFactory(identifier, out var key)) return key;

        if (identifier.Contains(':'))
        {
            throw new ToolInputException("bad_formkey",
                $"'{identifier}' looks like a FormKey but is malformed. Expected 'XXXXXX:Plugin.esp'.");
        }

        try
        {
            if (LinkCache(loadOrder).TryResolve<ISkyrimMajorRecordGetter>(identifier, out var rec)) return rec.FormKey;
        }
        catch
        {
            // fall through to the explicit not-found error
        }

        throw new ToolInputException("record_not_found",
            $"No record with editor ID '{identifier}' found in the load order. " +
            "Pass a FormKey ('05ACE4:Skyrim.esm') if the editor ID is unknown.");
    }

    // ---------------------------------------------------------------------
    // Reading
    // ---------------------------------------------------------------------

    /// <summary>Decodes one COBJ getter into a recipe view.</summary>
    public static RecipeView Decode(
        LoadedLoadOrder loadOrder,
        IConstructibleObjectGetter cobj,
        string definedIn,
        string winningPlugin,
        int overrideCount)
    {
        var ingredients = new List<IngredientView>();
        foreach (var entry in cobj.Items ?? Enumerable.Empty<IContainerEntryGetter>())
        {
            var item = entry.Item;
            if (item is null) continue;
            ingredients.Add(new IngredientView(
                Resolve(loadOrder, item.Item.FormKey), item.Count));
        }

        var conditions = new List<ConditionView>();
        foreach (var cond in cobj.Conditions ?? Enumerable.Empty<IConditionGetter>())
        {
            conditions.Add(DecodeCondition(loadOrder, cond));
        }

        return new RecipeView(
            cobj.FormKey.ToString(),
            cobj.EditorID,
            definedIn,
            winningPlugin,
            overrideCount,
            ResolveNullable(loadOrder, cobj.CreatedObject.FormKey),
            cobj.CreatedObjectCount,
            ResolveNullable(loadOrder, cobj.WorkbenchKeyword.FormKey),
            ingredients,
            conditions);
    }

    private static ConditionView DecodeCondition(LoadedLoadOrder loadOrder, IConditionGetter cond)
    {
        var data = cond.Data;
        var value = cond is IConditionFloatGetter cf ? cf.ComparisonValue : 0f;

        var flags = new List<string>();
        if (cond.Flags.HasFlag(Condition.Flag.OR)) flags.Add("OR");
        if (cond.Flags.HasFlag(Condition.Flag.SwapSubjectAndTarget)) flags.Add("SwapSubjectAndTarget");

        var runOn = data.RunOnType == Condition.RunOnType.Subject ? null : data.RunOnType.ToString();
        var reference = ResolveNullable(loadOrder, data.Reference.FormKey);

        // Surface the form-reference parameters (perk, keyword, item, …) that actually
        // distinguish one condition from another; bookkeeping fields are skipped.
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var prop in data.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (SkipConditionParams.Contains(prop.Name)) continue;
            FormKey? key;
            try { key = LinkKey(prop.GetValue(data)); }
            catch { continue; }
            if (key is null) continue;

            var r = Resolve(loadOrder, key.Value);
            parameters[prop.Name] = r.EditorId is null ? r.FormKey : $"{r.FormKey} ({r.EditorId})";
        }

        return new ConditionView(
            data.Function.ToString(),
            cond.CompareOperator.ToString(),
            value,
            runOn,
            reference,
            parameters,
            flags);
    }

    /// <summary>Pulls a FormKey out of a FormLink / FormLinkNullable / FormLinkOrIndex value.</summary>
    private static FormKey? LinkKey(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case IFormLinkGetter fl:
                return fl.FormKey.IsNull ? null : fl.FormKey;
        }

        // FormLinkOrIndex exposes the underlying link via a Link property.
        var link = value.GetType().GetProperty("Link")?.GetValue(value);
        if (link is IFormLinkGetter linked && !linked.FormKey.IsNull) return linked.FormKey;
        return null;
    }

    /// <summary>
    /// Every COBJ in the load order whose winning version produces <paramref name="itemKey"/>,
    /// each with its override chain. This is the reverse lookup ("the recipe for an iron sword").
    /// </summary>
    public static List<(IConstructibleObjectGetter Cobj, string DefinedIn, string Winner, int Overrides)>
        RecipesProducing(LoadedLoadOrder loadOrder, FormKey itemKey)
    {
        // Aggregate the COBJ override chain so we report the WINNING version of each recipe.
        var winners = new Dictionary<FormKey, (IConstructibleObjectGetter Cobj, string Winner, int Overrides)>();
        foreach (var loaded in loadOrder.Plugins)
        {
            foreach (var cobj in loaded.Mod.ConstructibleObjects)
            {
                winners.TryGetValue(cobj.FormKey, out var prev);
                winners[cobj.FormKey] = (cobj, loaded.Entry.FileName, prev.Overrides + 1);
            }
        }

        return winners
            .Where(kv => kv.Value.Cobj.CreatedObject.FormKey == itemKey)
            .Select(kv => (kv.Value.Cobj, kv.Key.ModKey.FileName.ToString(), kv.Value.Winner, kv.Value.Overrides))
            .OrderBy(t => t.Item1.EditorID, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ---------------------------------------------------------------------
    // Writing
    // ---------------------------------------------------------------------

    /// <summary>Applies recipe edits to a target COBJ. Null arguments leave that aspect unchanged.</summary>
    public static IReadOnlyList<string> Apply(
        LoadedLoadOrder loadOrder,
        ConstructibleObject target,
        string? output,
        int? outputCount,
        string? workbench,
        IReadOnlyList<IngredientSpec>? ingredients,
        IReadOnlyList<ConditionSpec>? conditions)
    {
        var notes = new List<string>();

        if (output is not null)
        {
            if (output.Equals("null", StringComparison.OrdinalIgnoreCase)) target.CreatedObject.SetToNull();
            else target.CreatedObject.SetTo(ResolveAnyFormKey(loadOrder, output));
        }

        if (outputCount is not null)
        {
            if (outputCount < 0) throw new ToolInputException("invalid_input", "outputCount must be >= 0.");
            target.CreatedObjectCount = (ushort)outputCount.Value;
        }

        if (workbench is not null)
        {
            if (workbench.Equals("null", StringComparison.OrdinalIgnoreCase)) target.WorkbenchKeyword.SetToNull();
            else target.WorkbenchKeyword.SetTo(ResolveAnyFormKey(loadOrder, workbench));
        }

        if (ingredients is not null)
        {
            // Replace the whole ingredient list — clear semantics the agent can reason about.
            target.Items = new ExtendedList<ContainerEntry>();
            foreach (var spec in ingredients)
            {
                if (spec.Count < 1) throw new ToolInputException("invalid_input",
                    $"Ingredient '{spec.Item}' has count {spec.Count}; must be >= 1.");
                var entry = new ContainerEntry { Item = new ContainerItem { Count = spec.Count } };
                entry.Item.Item.SetTo(ResolveAnyFormKey(loadOrder, spec.Item));
                target.Items.Add(entry);
            }
            notes.Add($"ingredients replaced ({ingredients.Count} line(s))");
        }

        if (conditions is not null)
        {
            target.Conditions.Clear(); // init-only list, pre-initialised by the record ctor
            foreach (var spec in conditions) target.Conditions.Add(BuildCondition(loadOrder, spec));
            notes.Add($"conditions replaced ({conditions.Count})");
        }

        return notes;
    }

    /// <summary>Builds a single ConditionFloat from an arbitrary condition spec.</summary>
    private static Condition BuildCondition(LoadedLoadOrder loadOrder, ConditionSpec spec)
    {
        var dataType = ConditionDataType(spec.Function);
        var data = (ConditionData)System.Activator.CreateInstance(dataType)!;

        if (spec.RunOn is not null)
        {
            if (!Enum.TryParse<Condition.RunOnType>(spec.RunOn, ignoreCase: true, out var runOn))
            {
                throw new ToolInputException("invalid_input",
                    $"RunOn '{spec.RunOn}' is not valid. Options: {string.Join(", ", Enum.GetNames<Condition.RunOnType>())}.");
            }
            data.RunOnType = runOn;
        }

        if (spec.Reference is not null && !spec.Reference.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            data.Reference.SetTo(ResolveAnyFormKey(loadOrder, spec.Reference));
        }

        foreach (var (name, raw) in spec.Parameters ?? new Dictionary<string, string>())
        {
            ApplyConditionParam(loadOrder, data, dataType, name, raw);
        }

        if (!Enum.TryParse<CompareOperator>(spec.Operator, ignoreCase: true, out var op))
        {
            throw new ToolInputException("invalid_input",
                $"Operator '{spec.Operator}' is not valid. Options: {string.Join(", ", Enum.GetNames<CompareOperator>())}.");
        }

        var flags = (Condition.Flag)0;
        if (spec.Or) flags |= Condition.Flag.OR;
        if (spec.SwapSubjectAndTarget) flags |= Condition.Flag.SwapSubjectAndTarget;

        return new ConditionFloat
        {
            CompareOperator = op,
            ComparisonValue = spec.Value,
            Flags = flags,
            Data = data,
        };
    }

    private static Type ConditionDataType(string function)
    {
        var asm = typeof(ConstructibleObject).Assembly;
        // Mutagen names each function's data type "<Function>ConditionData".
        var type = asm.GetType($"Mutagen.Bethesda.Skyrim.{function}ConditionData")
            ?? asm.GetTypes().FirstOrDefault(t =>
                t.Name.Equals($"{function}ConditionData", StringComparison.OrdinalIgnoreCase)
                && !t.IsAbstract);

        if (type is null)
        {
            throw new ToolInputException("unknown_condition_function",
                $"No condition function named '{function}'. Use the exact CK function name " +
                "(e.g. 'HasPerk', 'GetItemCount', 'HasKeyword') — see read_recipe output for examples.");
        }

        return type;
    }

    /// <summary>Sets one parameter on a condition data object, handling all link/scalar shapes.</summary>
    private static void ApplyConditionParam(
        LoadedLoadOrder loadOrder, ConditionData data, Type dataType, string name, string raw)
    {
        var function = ((IConditionDataGetter)data).Function;
        var prop = dataType.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
            ?? dataType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolInputException("unknown_condition_parameter",
                $"'{name}' is not a parameter of {function}. Parameters: " +
                string.Join(", ", dataType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => !SkipConditionParams.Contains(p.Name)).Select(p => p.Name)));

        var propType = prop.PropertyType;

        // FormLinkOrIndex<T>: construct with the data object as the flag-carrying parent.
        if (IsFormLinkOrIndex(propType, out var orIndexArg))
        {
            var key = ResolveAnyFormKey(loadOrder, raw);
            var concrete = typeof(FormLinkOrIndex<>).MakeGenericType(orIndexArg);
            var instance = System.Activator.CreateInstance(concrete, new object?[] { data, key });
            prop.SetValue(data, instance);
            return;
        }

        // Plain FormLink / FormLinkNullable: get-only, mutate via SetTo / SetToNull.
        var current = prop.GetValue(data);
        if (current is not null && current.GetType().GetMethod("SetTo", new[] { typeof(FormKey) }) is { } setTo)
        {
            if (raw.Equals("null", StringComparison.OrdinalIgnoreCase))
            {
                current.GetType().GetMethod("SetToNull", Type.EmptyTypes)?.Invoke(current, null);
                return;
            }
            setTo.Invoke(current, new object?[] { ResolveAnyFormKey(loadOrder, raw) });
            return;
        }

        // Settable scalar (enum / number / bool / string).
        if (!prop.CanWrite)
        {
            throw new ToolInputException("unknown_condition_parameter",
                $"Parameter '{prop.Name}' on {function} can't be set directly.");
        }

        prop.SetValue(data, ConvertScalar(propType, raw, prop.Name, function.ToString()));
    }

    private static object? ConvertScalar(Type type, string raw, string field, string function)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        var valueType = underlying ?? type;

        if (raw.Equals("null", StringComparison.OrdinalIgnoreCase) &&
            (underlying is not null || !type.IsValueType))
        {
            return null;
        }

        if (valueType == typeof(string)) return raw;
        if (valueType.IsEnum) return Enum.Parse(valueType, raw, ignoreCase: true);
        if (valueType == typeof(bool)) return bool.Parse(raw);
        if (valueType.IsPrimitive || valueType == typeof(decimal))
        {
            return raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? Convert.ChangeType(Convert.ToUInt64(raw[2..], 16), valueType)
                : Convert.ChangeType(raw, valueType, System.Globalization.CultureInfo.InvariantCulture);
        }

        throw new ToolInputException("unknown_condition_parameter",
            $"Parameter '{field}' on {function} has type {valueType.Name}, which can't be set from text.");
    }

    private static bool IsFormLinkOrIndex(Type type, out Type argument)
    {
        argument = typeof(object);
        var match = new[] { type }.Concat(type.GetInterfaces())
            .FirstOrDefault(t => t.IsGenericType && t.Name.StartsWith("IFormLinkOrIndex", StringComparison.Ordinal));
        if (match is null) return false;
        argument = match.GetGenericArguments()[0];
        return true;
    }
}
