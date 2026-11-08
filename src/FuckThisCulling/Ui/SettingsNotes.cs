using FuckThisCulling.Interop;
using UnityEngine;

namespace FuckThisCulling;

/// <summary>
/// Draws the "Read me first" note at the top of the plugin's F12 menu: the latency recommendation, plus a compatibility warning when Smoothie is loaded.
/// </summary>
/// <remarks>
/// Menu-only IMGUI inside ConfigurationManager's layout traversal; it performs no actions and writes no configuration (Smoothie's is only read through
/// <see cref="SmoothieCullingFixes"/>). The rich-text label style is cached on first draw. Main-thread only.
/// </remarks>
internal sealed class SettingsNotes
{
    // Hi-Z results return from the GPU a few frames late; a shorter CPU frame queue shortens that delay. The EFT label and values are verified against this
    // EFT build (GraphicsSettingsTab "Ui/Settings/NVidiaReflexType" = "NVIDIA Reflex Low Latency:", values off / on / on and boost). EFT has no AMD
    // Anti-Lag option of its own: it is a per-application AMD Software driver setting.
    private const string Recommendation =
        "<b>Strongly recommended: turn on NVIDIA Reflex (EFT Settings > Graphics > \"NVIDIA Reflex Low Latency\" > on) " +
        "or AMD Anti-Lag (AMD Software driver setting for EscapeFromTarkov.exe).</b>";

    private const string Reason =
        "Hi-Z visibility results return from the GPU a few frames late. A shorter CPU frame queue makes hidden objects reappear sooner, " +
        "which reduces pop-in. This is a recommendation, not a requirement.";

    private const string SmoothieHeading =
        "<b>Smoothie detected.</b> Before the raid, turn these OFF in F12 > Smoothie > \"3. Other fixes\":";

    private const string StateOn = " <color=#ff8a65>[currently ON]</color>";
    private const string StateOff = " <color=#81c784>[currently off]</color>";

    private readonly SmoothieCullingFixes _smoothie;
    private GUIStyle _style;

    /// <summary>Creates the notes drawer over the Smoothie probe.</summary>
    /// <param name="smoothie">Read-only view of Smoothie's culling-related fixes.</param>
    internal SettingsNotes(SmoothieCullingFixes smoothie)
    {
        _smoothie = smoothie;
    }

    /// <summary>Draws the notes; the Smoothie block appears only when Smoothie is loaded.</summary>
    internal void Draw()
    {
        _style ??= new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true };
        GUILayout.Label(Recommendation, _style);
        GUILayout.Label(Reason, _style);
        if (!_smoothie.Loaded)
            return;

        GUILayout.Space(6f);
        GUILayout.Label(SmoothieHeading, _style);
        GUILayout.Label(
            "- \"" + SmoothieCullingFixes.HideCoveredKey + "\"" + State(_smoothie.HideCovered)
            + "\n  Incompatible: it writes the same renderer flags Hi-Z culling owns.",
            _style);
        GUILayout.Label(
            "- \"" + SmoothieCullingFixes.SkipOutOfViewKey + "\"" + State(_smoothie.SkipOutOfView)
            + "\n  Not recommended with Hi-Z culling. This also covers \"" + SmoothieCullingFixes.SkipTooFarKey + "\"" + State(_smoothie.SkipTooFar) + ".",
            _style);
    }

    // Unknown (entry missing in Smoothie's config) shows the advice without a state.
    private static string State(bool? value) => value switch
    {
        true => StateOn,
        false => StateOff,
        _ => ""
    };
}
