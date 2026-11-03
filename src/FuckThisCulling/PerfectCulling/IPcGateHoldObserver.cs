using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Engine <c>DisabledLods</c> observer of the gate's own detail holds, bound through <c>PcGeometryGate.BindHoldObserver</c> (null otherwise).
/// </summary>
/// <remarks>
/// A disabled LODGroup draws every level of any drawable member, so <see cref="DetailDrawable"/> runs BEFORE every gate write that stops holding a
/// detail hidden or makes it drawable, <see cref="DetailHidden"/> AFTER a gate hide, and <see cref="AllDetailsDrawable"/> before Restore writes
/// the exact baselines. They never fail the gate: the engine side is exception-contained.
/// </remarks>
internal interface IPcGateHoldObserver
{
    /// <summary>Called after the gate hides a detail renderer.</summary>
    /// <param name="renderer">The hidden detail.</param>
    void DetailHidden(Renderer renderer);

    /// <summary>Called before a gate write that stops holding a detail hidden or makes it drawable.</summary>
    /// <param name="renderer">The detail about to become drawable.</param>
    void DetailDrawable(Renderer renderer);

    /// <summary>Called before Restore writes the exact baselines: every detail the gate holds is about to become drawable.</summary>
    void AllDetailsDrawable();
}
