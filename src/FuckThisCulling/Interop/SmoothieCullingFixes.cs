using System;
using BepInEx.Bootstrap;
using BepInEx.Configuration;

namespace FuckThisCulling.Interop;

/// <summary>
/// Read-only view of the on/off state of Smoothie's culling-related fixes, so the F12 notes can tell the user which ones to turn off (soft interop, persisted contract: see AGENTS.md).
/// </summary>
/// <remarks>
/// Smoothie (BepInEx GUID <see cref="PluginGuid"/>, verified against Smoothie commit 748cf2d, <c>src/Smoothie/Plugin.cs</c>) binds three overlapping fixes in config section
/// <see cref="Section"/>: <see cref="HideCoveredKey"/> (writes the renderer flags Hi-Z culling owns, so it is incompatible), <see cref="SkipOutOfViewKey"/> and
/// <see cref="SkipTooFarKey"/> (Unity LOD-work skipping, not recommended alongside Hi-Z culling). The keys equal Smoothie's display strings; renaming any of them in Smoothie
/// makes the matching state unknown (null), never an error.
/// <para>
/// The plugin lookup and the three <c>ConfigFile.TryGetEntry</c> calls run once, on first use: the Chainloader has finished by the time the menu draws. Entry references are cached and
/// read per call (a cheap property read). Smoothie's configuration is never written. Every failure is contained here, so a drawer calling this cannot throw.
/// </para>
/// Main-thread only.
/// </remarks>
internal sealed class SmoothieCullingFixes
{
    /// <summary>Smoothie's plugin GUID; must match its <c>BepInPlugin</c> attribute.</summary>
    internal const string PluginGuid = "com.tominocz.smoothie";

    /// <summary>Smoothie's config section holding the three fixes.</summary>
    internal const string Section = "3. Other fixes";

    /// <summary>Key (equal to Smoothie's display string) of the covered-object hiding fix; incompatible with Hi-Z culling.</summary>
    internal const string HideCoveredKey = "Hide objects covered by nearer ones (experimental)";

    /// <summary>Key of the LOD-work skip for objects out of view; not recommended with Hi-Z culling.</summary>
    internal const string SkipOutOfViewKey = "Skip LOD work for objects you cannot see";

    /// <summary>Key of the LOD-work skip for objects too far to draw (dependent on <see cref="SkipOutOfViewKey"/>); not recommended with Hi-Z culling.</summary>
    internal const string SkipTooFarKey = "Skip LOD work for objects too far to draw";

    private bool _resolved;
    private bool _loaded;
    private ConfigEntry<bool> _hideCovered;
    private ConfigEntry<bool> _skipOutOfView;
    private ConfigEntry<bool> _skipTooFar;

    /// <summary>True when Smoothie is loaded (present in the Chainloader with a live instance).</summary>
    internal bool Loaded
    {
        get
        {
            EnsureResolved();
            return _loaded;
        }
    }

    /// <summary>Current value of <see cref="HideCoveredKey"/>, or null when Smoothie is absent or has no such entry.</summary>
    internal bool? HideCovered
    {
        get
        {
            EnsureResolved();
            return _hideCovered?.Value;
        }
    }

    /// <summary>Current value of <see cref="SkipOutOfViewKey"/>, or null when Smoothie is absent or has no such entry.</summary>
    internal bool? SkipOutOfView
    {
        get
        {
            EnsureResolved();
            return _skipOutOfView?.Value;
        }
    }

    /// <summary>Current value of <see cref="SkipTooFarKey"/>, or null when Smoothie is absent or has no such entry.</summary>
    internal bool? SkipTooFar
    {
        get
        {
            EnsureResolved();
            return _skipTooFar?.Value;
        }
    }

    private void EnsureResolved()
    {
        if (_resolved)
            return;
        _resolved = true;
        try
        {
            if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) || info.Instance == null)
                return;
            _loaded = true;
            var config = info.Instance.Config;
            _hideCovered = Find(config, HideCoveredKey);
            _skipOutOfView = Find(config, SkipOutOfViewKey);
            _skipTooFar = Find(config, SkipTooFarKey);
        }
        catch (Exception error)
        {
            // Advice without states is still correct; the entries stay null.
            Log.InfoOnce("smoothie-settings", "Smoothie settings lookup failed; its on/off state is not shown: " + error.Message);
        }
    }

    // A missing entry or a bound type other than bool leaves the state unknown.
    private static ConfigEntry<bool> Find(ConfigFile config, string key)
    {
        try
        {
            return config.TryGetEntry(new ConfigDefinition(Section, key), out ConfigEntry<bool> entry) ? entry : null;
        }
        catch (InvalidCastException)
        {
            return null;
        }
    }
}
