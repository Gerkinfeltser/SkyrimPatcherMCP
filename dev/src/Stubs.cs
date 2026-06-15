// Minimal stand-ins for the types BuildAdaptation transitively needs, so the engine harness can
// compile the REAL Engine/*.cs without dragging in the MO2 discovery / hosting layers.
namespace SkyrimPatcherMcp
{
    public sealed class ToolInputException : System.Exception
    {
        public string Reason { get; }
        public ToolInputException(string reason, string message) : base(message) => Reason = reason;
    }
}

namespace SkyrimPatcherMcp.Mo2
{
    public sealed record PluginEntry
    {
        public required int Index { get; init; }
        public required string FileName { get; init; }
        public required bool Enabled { get; init; }
        public required bool ManagedByMo2 { get; init; }
        public string? Source { get; init; }
        public string? FilePath { get; init; }
    }
}

namespace SkyrimPatcherMcp.Engine
{
    using Mutagen.Bethesda.Skyrim;
    using SkyrimPatcherMcp.Mo2;

    public sealed class LoadedPlugin
    {
        public required PluginEntry Entry { get; init; }
        public required ISkyrimModGetter Mod { get; init; }
    }

    public sealed class LoadedLoadOrder
    {
        public required string ProfileName { get; init; }
        public required System.Collections.Generic.IReadOnlyList<LoadedPlugin> Plugins { get; init; }
        public required System.Collections.Generic.IReadOnlyList<string> LoadErrors { get; init; }
    }
}
