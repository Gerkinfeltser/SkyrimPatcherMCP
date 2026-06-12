using System.Globalization;
using System.Reflection;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;

namespace SkyrimPatcherMcp.Engine;

public sealed record FieldChange(string Plugin, string Value);

public sealed record FieldDiff
{
    public required string Field { get; init; }

    /// <summary>The base value plus every transition, in load order. First entry is the defining plugin.</summary>
    public required IReadOnlyList<FieldChange> Changes { get; init; }

    /// <summary>The plugin that introduced the value that ends up winning in-game.</summary>
    public required string WinnerPlugin { get; init; }

    public required string WinnerValue { get; init; }
}

public sealed record DiffResult
{
    /// <summary>Fields where at least one override actually changes the value.</summary>
    public required IReadOnlyList<FieldDiff> ChangedFields { get; init; }

    /// <summary>Overrides that change nothing relative to the previous record in the chain (ITM-like).</summary>
    public required IReadOnlyList<string> IdenticalOverrides { get; init; }
}

/// <summary>
/// Generic, reflection-based field diff over Mutagen getter interfaces.
///
/// Values are rendered to canonical strings and compared as strings — pragmatic v1.
/// Rendering handles form links (as FormKeys), collections (count + items, truncated),
/// byte blobs (length only), and nested record structures (recursively, depth-limited).
/// Per-record-type Loqui equality masks can replace this where output proves noisy.
/// </summary>
public static class RecordDiffer
{
    private const int MaxDepth = 4;
    private const int MaxItems = 24;

    /// <summary>Bookkeeping properties that always differ or never matter for conflict resolution.</summary>
    private static readonly HashSet<string> SkippedProperties = new(StringComparer.Ordinal)
    {
        "FormKey", "FormVersion", "Version2", "VersionControl",
        "Registration", "StaticRegistration", "IsCompressed", "Timestamp", "UnknownGroupData",
    };

    /// <summary>Renders any record field value to the same canonical string used for diffing.</summary>
    public static string RenderValue(object? value) => Render(value, depth: 0);

    /// <summary>Renders every (non-bookkeeping) field of one record, in stable alphabetical order.</summary>
    public static List<(string Field, string Value)> RenderRecord(
        Type getterInterface, IMajorRecordGetter record, bool includeNullFields = false)
    {
        var result = new List<(string, string)>();
        foreach (var property in CollectProperties(getterInterface))
        {
            var value = RenderProperty(property, record);
            if (!includeNullFields && value == "null") continue;
            result.Add((property.Name, value));
        }

        return result;
    }

    public static DiffResult Diff(
        Type getterInterface,
        IReadOnlyList<(string Plugin, IMajorRecordGetter Record)> chain)
    {
        var properties = CollectProperties(getterInterface);
        var changedFields = new List<FieldDiff>();
        var changesPerOverride = new int[chain.Count];

        foreach (var property in properties)
        {
            var rendered = chain.Select(c => RenderProperty(property, c.Record)).ToList();

            var changes = new List<FieldChange> { new(chain[0].Plugin, rendered[0]) };
            for (var i = 1; i < rendered.Count; i++)
            {
                if (!string.Equals(rendered[i], rendered[i - 1], StringComparison.Ordinal))
                {
                    changes.Add(new FieldChange(chain[i].Plugin, rendered[i]));
                    changesPerOverride[i]++;
                }
            }

            if (changes.Count > 1)
            {
                changedFields.Add(new FieldDiff
                {
                    Field = property.Name,
                    Changes = changes,
                    WinnerPlugin = changes[^1].Plugin,
                    WinnerValue = changes[^1].Value,
                });
            }
        }

        var identical = new List<string>();
        for (var i = 1; i < chain.Count; i++)
        {
            if (changesPerOverride[i] == 0) identical.Add(chain[i].Plugin);
        }

        return new DiffResult { ChangedFields = changedFields, IdenticalOverrides = identical };
    }

    private static List<PropertyInfo> CollectProperties(Type getterInterface)
    {
        // Interface reflection doesn't include inherited members — walk the whole hierarchy.
        return getterInterface.GetInterfaces().Prepend(getterInterface)
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Where(p => p.GetIndexParameters().Length == 0 && !SkippedProperties.Contains(p.Name))
            .GroupBy(p => p.Name)
            .Select(g => g.First())
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static string RenderProperty(PropertyInfo property, object instance)
    {
        try
        {
            return Render(property.GetValue(instance), depth: 0);
        }
        catch (Exception ex)
        {
            var inner = ex is TargetInvocationException { InnerException: not null } tie
                ? tie.InnerException!
                : ex;
            return $"<unreadable: {inner.GetType().Name}>";
        }
    }

    private static string Render(object? value, int depth)
    {
        if (value is null) return "null";
        if (depth > MaxDepth) return "…";

        switch (value)
        {
            case string s: return $"\"{s}\"";
            case bool b: return b ? "true" : "false";
            case Enum e: return e.ToString();
            case IFormLinkIdentifier link: return link.FormKey.ToString();
            case IEnumerable<byte> bytes: return $"<{bytes.Count()} bytes>";
        }

        var type = value.GetType();

        if (type.IsPrimitive || value is decimal)
        {
            return value is IFormattable formattable
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : value.ToString()!;
        }

        if (value is System.Collections.IEnumerable enumerable)
        {
            var items = new List<string>();
            var count = 0;
            foreach (var item in enumerable)
            {
                count++;
                if (items.Count < MaxItems) items.Add(Render(item, depth + 1));
            }

            var suffix = count > MaxItems ? $", …+{count - MaxItems} more" : "";
            return $"[{count}: {string.Join(", ", items)}{suffix}]";
        }

        // Types with a meaningful ToString (FormKey, ModKey, translated strings, point structs…).
        var toString = type.GetMethod("ToString", Type.EmptyTypes);
        if (toString is not null &&
            toString.DeclaringType != typeof(object) &&
            toString.DeclaringType != typeof(ValueType))
        {
            var text = value.ToString();
            if (!string.IsNullOrEmpty(text) && text != type.FullName) return text;
        }

        // Structured object: render public properties recursively.
        var parts = new List<string>();
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(p => p.GetIndexParameters().Length == 0 && !SkippedProperties.Contains(p.Name))
                     .OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (parts.Count >= MaxItems)
            {
                parts.Add("…");
                break;
            }

            string renderedValue;
            try
            {
                renderedValue = Render(property.GetValue(value), depth + 1);
            }
            catch
            {
                renderedValue = "<unreadable>";
            }

            parts.Add($"{property.Name}={renderedValue}");
        }

        return parts.Count == 0 ? type.Name : $"{{{string.Join(", ", parts)}}}";
    }
}
