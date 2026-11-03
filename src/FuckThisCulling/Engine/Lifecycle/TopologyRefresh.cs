using System;
using System.Collections;
using FuckThisCulling.PerfectCulling;

namespace FuckThisCulling.Engine;

/// <summary>
/// The single copy of the active-engine PC topology refresh order, run after the caller has restored the engine. Every step runs to completion in one call
/// and its enumerator is disposed even when it throws.
/// </summary>
internal static class TopologyRefresh
{
    /// <summary>
    /// Runs the refresh in order: gate topology (repeated until <see cref="PcGeometryGate.TopologyValid"/>), snapshot, lights, the gate reconcile with
    /// <c>keepVisibility</c> false, the engine's PC membership refresh and the shadow finalize.
    /// </summary>
    /// <param name="gate">The Perfect Culling gate whose topology is rebuilt.</param>
    /// <param name="engine">The restored active engine whose membership and shadows are refreshed.</param>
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
