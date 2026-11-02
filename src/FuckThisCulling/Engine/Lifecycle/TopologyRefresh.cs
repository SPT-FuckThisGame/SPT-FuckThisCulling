using System;
using System.Collections;
using FuckThisCulling.PerfectCulling;

namespace FuckThisCulling.Engine;

// The single copy of the active-engine PC topology refresh order, run after the caller has restored the engine.
internal static class TopologyRefresh
{
    internal static void Steps(PcGeometryGate gate, VisibilityEngine engine)
    {
        do
        {
            Drain(gate.PrepareTopology());
        }
        while (!gate.TopologyValid);
        Drain(gate.SnapshotSteps());
        Drain(gate.LightSteps());
        Drain(gate.ReconcileSteps(false));
        Drain(engine.RefreshPcMembershipSteps());
        Drain(engine.ShadowFinalizeSteps());
    }

    private static void Drain(IEnumerator work)
    {
        try
        {
            while (work.MoveNext())
            {
            }
        }
        finally
        {
            (work as IDisposable)?.Dispose();
        }
    }
}
