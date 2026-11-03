using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The suppression state of one PC shadow LOD (or one standalone sibling shadow proxy) renderer. A passive record: two components link it by reference,
/// so the fields are <c>internal</c>. The shadow policy writes every field except <see cref="lodGroup"/>, which only the disabled-LOD controller writes.
/// </summary>
internal sealed class ShadowLodState
{
    /// <summary>The renderer this state suppresses; null once a sibling proxy was retired.</summary>
    internal Renderer renderer;

    /// <summary>The disabled-LOD group this renderer is a shadow member of, if any. Written only by <see cref="DisabledLodController"/> and <see cref="LodGroupResolver"/>.</summary>
    internal DisabledLodGroup lodGroup;

    /// <summary>The number of shadow groups that still require this renderer to draw.</summary>
    internal int drawGroups;

    /// <summary>Whether the renderer is currently suppressed (no group requires it to draw).</summary>
    internal bool suppressed;

    /// <summary>Whether this is a standalone sibling proxy rather than a PC shadow LOD.</summary>
    internal bool sibling;

    // We wrote enabled=false (no external enabled writer); undone only while it is still false.
    /// <summary>Whether the plugin itself wrote <c>enabled=false</c> for this suppressed renderer.</summary>
    internal bool disabledByUs;

    /// <summary>Whether the handoff captured this renderer's native baseline.</summary>
    internal bool handoffBaselineCaptured;

    /// <summary>Whether the captured handoff baseline was eligible for suppression.</summary>
    internal bool handoffEligible;
}
