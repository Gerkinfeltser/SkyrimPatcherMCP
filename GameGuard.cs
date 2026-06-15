using System.Diagnostics;

namespace SkyrimPatcherMcp;

/// <summary>
/// Refuses to read or write the load order while Skyrim is running.
///
/// While the game is open MO2 may hold files open, the on-disk load order can be
/// mid-write, and — most importantly — a plugin the running game has mapped must never
/// be touched. This is checked at the one entry point every tool passes through
/// (<see cref="Mo2.Mo2Paths.Discover"/>), so a game launched mid-session is caught on
/// the next tool call.
/// </summary>
public static class GameGuard
{
    // Special Edition, Anniversary Edition and the GOG build all run as SkyrimSE.exe.
    // (This server supports Special Edition only.)
    private static readonly string[] GameProcessNames = ["SkyrimSE"];

    public static void EnsureGameNotRunning()
    {
        foreach (var name in GameProcessNames)
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(name);
            }
            catch
            {
                // If process enumeration isn't available, don't block work on a diagnostic failure.
                continue;
            }

            try
            {
                if (processes.Length > 0)
                {
                    throw new ToolInputException("game_running",
                        $"Skyrim ({name}.exe) appears to be running. This server will not read or write the " +
                        "load order while the game is open — close Skyrim (and let Mod Organizer 2 finish " +
                        "releasing files), then try again.");
                }
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }
    }
}
