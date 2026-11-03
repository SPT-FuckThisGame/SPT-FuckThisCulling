using System;
using System.IO;

namespace FuckThisCulling;

/// <summary>
/// Where this mod reads and writes files.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description><see cref="PluginDir"/>: <c>BepInEx/plugins/&lt;ModName&gt;/</c>, shipped files only. Read-only; never write there.</description></item>
/// <item><description><see cref="ConfigDir"/>: <c>BepInEx/config/&lt;ModName&gt;/</c>, everything the mod creates at runtime; captures live in <c>ConfigDir/captures</c>.</description></item>
/// </list>
/// Folders are created lazily, only when a capture is written. Nothing is pruned.
/// </remarks>
internal static class ModPaths
{
    private const string CapturesFolder = "captures";

    private static string _configDir;
    private static string _pluginDir;

    /// <summary>
    /// The mod's runtime data folder under the BepInEx config path. Throws <see cref="InvalidOperationException"/> when BepInEx paths are not initialised
    /// and no root was set through <see cref="UseRoot"/>. The folder itself is not created here.
    /// </summary>
    internal static string ConfigDir => _configDir ??= Path.Combine(
        BepInEx.Paths.ConfigPath ?? throw new InvalidOperationException("BepInEx paths are not initialised; call ModPaths.UseRoot first"),
        PluginInfo.ModName);

    /// <summary>The captures folder path inside <see cref="ConfigDir"/>; does not create it (see <see cref="EnsureCaptures"/>).</summary>
    internal static string Captures => Path.Combine(ConfigDir, CapturesFolder);

    /// <summary>
    /// The folder the plugin assembly was loaded from (shipped bundles and native libraries); falls back to the BepInEx plugin path when the assembly has no location.
    /// Read-only.
    /// </summary>
    internal static string PluginDir => _pluginDir ??= ResolvePluginDir();

    /// <summary>Returns <see cref="Captures"/>, creating the folder on first use.</summary>
    internal static string EnsureCaptures()
    {
        var path = Captures;
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Redirects <see cref="ConfigDir"/> to a scratch folder. Editor fixtures run without an initialized <c>BepInEx.Paths</c>; production code never calls this.
    /// </summary>
    /// <param name="configDir">The scratch root; null or empty restores the BepInEx default.</param>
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
