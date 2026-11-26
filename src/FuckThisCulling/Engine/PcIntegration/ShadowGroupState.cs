using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// One set of shadow renderers that stays drawn while any of its linked colour details is visible: a PC shadow LOD group (<see cref="source"/> set) or the
/// siblings under one parent transform (<see cref="sibling"/> set). A passive record: the shadow policy keeps it in per-slot membership lists and hands it
/// to the shadow states by reference, so the fields are <c>internal</c>. Only <see cref="ShadowProxyController"/> writes them.
/// </summary>
internal sealed class ShadowGroupState
{
    /// <summary>The PC gate's group whose <c>Suppressed</c> flag mirrors this state; null for a sibling group.</summary>
    internal PcGeometryGate.ShadowLodGroup source;

    /// <summary>The shared parent transform of a sibling group; null for a PC group and for the root sibling group.</summary>
    internal Transform parent;

    /// <summary>Whether this is a sibling group rather than a PC shadow LOD group.</summary>
    internal bool sibling;

    /// <summary>Whether the group's shadow renderers are currently suppressed (no linked detail is visible).</summary>
    internal bool suppressed;

    /// <summary>The number of registered, non-retired details linked to the group.</summary>
    internal int linked;

    /// <summary>The number of linked details the engine does not own (still drawing).</summary>
    internal int visible;

    /// <summary>The number of linked details the engine owns whose shadow is currently kept drawing (<c>ShadowsOnly</c> hide within the preserved-shadow radius).</summary>
    internal int shadowKept;

    /// <summary>The shadow states the group keeps drawn.</summary>
    internal ShadowLodState[] shadows;
}
