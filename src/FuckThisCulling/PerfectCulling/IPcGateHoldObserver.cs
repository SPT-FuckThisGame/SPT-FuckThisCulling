using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

// Engine DisabledLods observer of the gate's own detail holds, bound through PcGeometryGate.BindHoldObserver (null otherwise). A disabled
// LODGroup draws every level of any drawable member, so DetailDrawable runs BEFORE every gate write that stops holding a detail hidden or
// makes it drawable, DetailHidden AFTER a gate hide, and AllDetailsDrawable before Restore writes the exact baselines. They never fail
// the gate: the engine side is exception-contained.
internal interface IPcGateHoldObserver
{
    void DetailHidden(Renderer renderer);
    void DetailDrawable(Renderer renderer);
    void AllDetailsDrawable();
}
