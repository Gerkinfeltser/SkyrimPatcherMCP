namespace SkyrimPatcherMcp.Tools;

/// <summary>
/// Shared parameter descriptions for the infrastructure options that repeat on almost every tool
/// (MO2 root/profile/reload and the write-tool safety flags). Centralising them keeps the MCP
/// tool schema — which the agent re-reads on every turn — as small as possible and guarantees one
/// consistent wording. Their behaviour is documented in full in the server instructions
/// (see Program.cs), so the per-parameter text here is deliberately terse.
/// </summary>
internal static class ToolText
{
    // --- Read/scan infrastructure (present on nearly every tool) ---
    internal const string Mo2Root = "MO2 root; default: MO2_ROOT env var, else auto-detect.";
    internal const string Profile = "MO2 profile; default: the active profile.";
    internal const string Reload = "Re-read the load order from disk (after MO2 changes).";

    // --- Write-tool safety flags (present on every patch-writing tool) ---
    internal const string DryRun = "If true (DEFAULT), nothing is written — returns a preview.";
    internal const string UpdateExisting =
        "Revise a patch this server made (loaded as base, installed or staged); refused for foreign plugins.";
    internal const string OverwriteExisting =
        "Overwrite an existing staged file of the same name (timestamped backup made first).";
}
