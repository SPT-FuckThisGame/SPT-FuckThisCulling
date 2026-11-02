using System;
using System.IO;

namespace FuckThisCulling;

// Where this mod reads and writes files.
//  - PluginDir: BepInEx/plugins/<ModName>/, shipped files only. Read-only; never write there.
//  - ConfigDir: BepInEx/config/<ModName>/, everything the mod creates at runtime; captures live in ConfigDir/captures.
// Folders are created lazily, only when a capture is written. Nothing is pruned.
internal static class ModPaths
{
    private const string CapturesFolder = "captures";

    private static string _configDir;
    private static string _pluginDir;

    internal static string ConfigDir => _configDir ??= Path.Combine(
        BepInEx.Paths.ConfigPath ?? throw new InvalidOperationException("BepInEx paths are not initialised; call ModPaths.UseRoot first"),
        PluginInfo.ModName);

    internal static string Captures => Path.Combine(ConfigDir, CapturesFolder);

    internal static string PluginDir => _pluginDir ??= ResolvePluginDir();

    // <ConfigDir>/captures, created on first use.
    internal static string EnsureCaptures()
    {
        var path = Captures;
        Directory.CreateDirectory(path);
        return path;
    }

    // Editor fixtures run without an initialized BepInEx.Paths, so they redirect the root to a scratch folder
    // (null restores the BepInEx default). Production code never calls this.
    internal static void UseRoot(string configDir)
    {
        _configDir = string.IsNullOrEmpty(configDir) ? null : configDir;
    }

    private static string ResolvePluginDir()
    {
        var location = typeof(ModPaths).Assembly.Location;
        return string.IsNullOrEmpty(location) ? BepInEx.Paths.PluginPath : Path.GetDirectoryName(location);
    }
}
