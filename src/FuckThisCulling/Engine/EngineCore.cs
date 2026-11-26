using System;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The CPU composition root of the engine's extracted state components. <see cref="VisibilityEngine"/> holds it; it is never handed to the components it builds, so no
/// component can reach a sibling through it.
/// </summary>
internal sealed class EngineCore
{
    #region Components

    /// <summary>The renderer registry: slot identity, the registered renderer and its kind, the membership flags and the owner bindings.</summary>
    internal RendererRegistry Registry { get; }
    /// <summary>The per-slot query boxes and the captured coverage settings.</summary>
    internal QueryBoxes Boxes { get; }
    /// <summary>The packet-validity guards of the GPU query ring and the packet generation. Built here so the lifecycle and the scheduler can reach them without the query pipeline.</summary>
    internal PacketGuards Guards { get; }
    /// <summary>The per-slot proof state (the desired, waiting and in-frustum marks and the confirmation clock) that the admission policy and the slot lifecycle write.</summary>
    internal CandidateTable Candidates { get; }
    /// <summary>The queue of slots with a hide pending, drained by <see cref="Scheduler"/>.</summary>
    internal HideQueue HideQueue { get; }
    /// <summary>The engine's owned hides and native baselines. Reads only; the mutation capability belongs to <see cref="Suppression"/>.</summary>
    internal SuppressionLedger Ledger { get; }
    /// <summary>The registered slots the PC gate holds hidden. Reads only; the mutation capability belongs to <see cref="GateHoldTracker"/>.</summary>
    internal GateHoldTable GateHolds { get; }
    /// <summary>The two-bit held/hidden GPU mirror; a projection over <see cref="Ledger"/>, <see cref="Candidates"/> and <see cref="GateHolds"/>.</summary>
    internal HeldMask HeldMask { get; }
    /// <summary>The background audit's slot membership and fast/cold lanes; a projection over the registry, boxes, ledger, candidates and hide queue.</summary>
    internal AuditLanes AuditLanes { get; }
    /// <summary>The view-change detector behind the delta cache's tiny-hole filtering. Holds no per-slot state.</summary>
    internal TinyHoleStability TinyHoleStability { get; }
    /// <summary>The LODGroup disable state machine: per-slot group links, dwell queue, audit and catch-up.</summary>
    internal DisabledLodController DisabledLods { get; }
    /// <summary>The uncertain-follow lanes: per-slot follow flags, the per-consume budget and the overflow queue.</summary>
    internal PcFollowLanes PcFollow { get; }
    /// <summary>The shadow policy: PC shadow LODs, sibling shadow proxies, group inheritance and the shadow renderer writes.</summary>
    internal ShadowProxyController Shadows { get; }
    /// <summary>The gate-hold observer: the PC gate's reports and the catch-up replay, over <see cref="GateHolds"/>. Holds the table's only writer.</summary>
    internal GateHoldTracker GateHoldTracker { get; }
    /// <summary>The hide and restore transitions and the startup claims: the only engine writer of renderer flags for Hi-Z hides. Holds the ledger's only writer.</summary>
    internal RendererSuppression Suppression { get; }
    /// <summary>The preserved-shadow sweep: converts owned hides between fully hidden and <c>ShadowsOnly</c> as the camera crosses the preserved-shadow radius. Writes renderers only through <see cref="Suppression"/>.</summary>
    internal PreservedShadowSweep ShadowSweep { get; }
    /// <summary>The off-screen behind hides: the bucket queues, the lane flags, the dispatch cone and the counters. Reads the ledger; never writes a renderer.</summary>
    internal BehindHides Behind { get; }
    /// <summary>The hide queue's scheduler: the per-frame hide budgets, the pending-hide pump steps and the external-disable retry pass. Writes renderers only through <see cref="Suppression"/>.</summary>
    internal HideScheduler Scheduler { get; }
    /// <summary>The admission policy of the occlusion proof: desired and waiting marks, the confirmation drain, the jitter requirement and the classification reset. Writes <see cref="Candidates"/>; queues hides through <see cref="Scheduler"/>.</summary>
    internal ConfirmationPolicy Confirmation { get; }
    /// <summary>The slot lifecycle: registration, invalidation, retirement, promotion, owner mutations, the dynamic geometry refresh, the handoff journal and the eligibility rules. The only <see cref="CandidateTable.SetInFrustum"/> caller; the consumer calls it, never the reverse.</summary>
    internal SlotLifecycle Lifecycle { get; }
    /// <summary>The background audits: the static-renderer sweep and the budgeted fast/cold-lane audit of the dynamic slots, with their per-frame budgets and the cold-recovery ticks. Calls <see cref="Lifecycle"/> for every mutation; the lifecycle never references it.</summary>
    internal CoverageAudit Audit { get; }
    /// <summary>The consumer of the GPU result: the changed-lane loop, the stale and expiry rules, the end-of-pump sequence and the consume timings. Writes the tables only through their owning components.</summary>
    internal ResultConsumer Consumer { get; }

    #endregion

    #region Construction

    /// <summary>
    /// Builds the components. The ledger and the gate hold table are created exactly once here. Each table's writer capability goes straight to its one
    /// holder (<see cref="Suppression"/>, <see cref="GateHoldTracker"/>) and is stored in no field of this class.
    /// </summary>
    /// <param name="settings">The plugin settings the query boxes read.</param>
    /// <param name="gate">The Perfect Culling gate; the disabled-LOD controller, the follow lanes and the suppression read its queries. May be null where no gate exists.</param>
    /// <param name="disableLods">The captured <c>DisableHiddenLodGroups</c> setting; fixed for the lifetime of the controller.</param>
    /// <param name="gameplayCamera">Resolves the gameplay camera the preserved-shadow radius is measured from; may return null.</param>
    /// <param name="restoreAll">The engine's full restore, handed to <see cref="Consumer"/>; it spans the freeze and the packet generation, which the engine root owns.</param>
    /// <param name="seams">The engine-root state and operations the slot lifecycle reads (the preparation flag, the camera mask, the subtree walk).</param>
    internal EngineCore(PluginSettings settings, PcGeometryGate gate, bool disableLods, Func<Camera> gameplayCamera, Action restoreAll, SlotLifecycle.EngineSeams seams)
    {
        Registry = new RendererRegistry();
        Boxes = new QueryBoxes(settings);
        Guards = new PacketGuards(Registry, Boxes);
        Candidates = new CandidateTable();
        HideQueue = new HideQueue();
        Ledger = SuppressionLedger.Create(0, out var ledgerWriter);
        GateHolds = GateHoldTable.Create(0, out var gateHoldWriter);
        HeldMask = new HeldMask(Ledger, Candidates, GateHolds);
        AuditLanes = new AuditLanes(Registry, Boxes, Ledger, Candidates, HideQueue);
        DisabledLods = new DisabledLodController(Registry, Ledger, GateHolds, gate, disableLods);
        Shadows = new ShadowProxyController(settings, Registry, Ledger, DisabledLods, gate, gameplayCamera);
        GateHoldTracker = new GateHoldTracker(GateHolds, gateHoldWriter, Ledger, Registry, HeldMask, DisabledLods, gate);
        Suppression = new RendererSuppression(settings, gate, Registry, Boxes, Candidates, HideQueue, Ledger, ledgerWriter, HeldMask, AuditLanes, DisabledLods, Shadows, GateHoldTracker);
        ShadowSweep = new PreservedShadowSweep(Ledger, Shadows, Suppression);
        Scheduler = new HideScheduler(settings, Registry, Boxes, Candidates, HideQueue, Ledger, AuditLanes, Suppression, Guards);
        TinyHoleStability = new TinyHoleStability(Boxes, settings);
        PcFollow = new PcFollowLanes(gate, Registry, PcFollowLanes.DefaultPerConsume);
        Behind = new BehindHides(settings, Registry, Boxes, Ledger, gate);
        Confirmation = new ConfirmationPolicy(Candidates, Scheduler, HeldMask, AuditLanes, Behind);
        Lifecycle = new SlotLifecycle(settings, gate, Registry, Boxes, Candidates, HideQueue, Ledger, HeldMask, AuditLanes, DisabledLods, Shadows, GateHoldTracker, PcFollow, Suppression,
            Behind, Scheduler, Confirmation, Guards, seams);
        Audit = new CoverageAudit(settings, Registry, Boxes, Candidates, HideQueue, Ledger, AuditLanes, Lifecycle);
        Consumer = new ResultConsumer(settings, gate, Registry, Boxes, Candidates, HideQueue, Ledger, AuditLanes, TinyHoleStability, DisabledLods, GateHoldTracker, Shadows,
            PcFollow, Suppression, ShadowSweep, Behind, Scheduler, Confirmation, Lifecycle, restoreAll);
    }

    /// <summary>
    /// Fixes the slot capacity and allocates every per-slot array in one step. The staged engine seals in finer steps so preparation can yield between them.
    /// </summary>
    /// <param name="capacity">The slot capacity.</param>
    internal void Seal(int capacity)
    {
        Registry.Seal(capacity);
        Boxes.Allocate(capacity);
        Candidates.Allocate(capacity);
        HideQueue.Allocate(capacity);
        Ledger.Allocate(capacity);
        GateHolds.Allocate(capacity);
        DisabledLods.Allocate(capacity);
        Shadows.Allocate(capacity);
        AuditLanes.Allocate(capacity);
        PcFollow.Allocate(capacity);
        Lifecycle.Allocate(capacity);
        Consumer.Allocate(capacity);
        Behind.Allocate(capacity);
    }

    #endregion

    #region Restore all

    /// <summary>
    /// Restore-all phase 1 (§2.5 step 1): releases every disabled LOD group, keeping the disabled or dwelling ones for <see cref="FinishRestoreAll"/>'s requeue.
    /// The engine root runs its own steps (unfreeze and the applied flag) between this and <see cref="FinishRestoreAll"/>; the order is fixed.
    /// </summary>
    internal void BeginRestoreAll() => DisabledLods.ReleaseAll(true);

    /// <summary>
    /// Restore-all phase 2 (§2.5 steps 4-8): clears the confirmation requeue and the pending hides, restores every owned slot newest-first (an off-screen
    /// behind hide goes back to its queue while its lane still reports far-behind, otherwise it is handed back), restores the sibling shadow proxies and
    /// requeues the LOD groups phase 1 released. Call after <see cref="BeginRestoreAll"/> and after the engine root's steps.
    /// </summary>
    /// <param name="cache">The delta cache the behind requeue reads; null before the staged allocation creates it.</param>
    /// <param name="generation">The engine's current packet generation, read after any unfreeze discarded the pending results.</param>
    /// <param name="behindHandBack">Called with the slot of a restored behind hide that did not go back to its queue. The engine root owns it: it reads PC follow, disposal and debug state, which no component may see.</param>
    internal void FinishRestoreAll(VisibilityDeltaCache cache, int generation, Action<int> behindHandBack)
    {
        Confirmation.ResetRequeue();
        Scheduler.ClearPending();
        while (Ledger.OwnedCount > 0)
        {
            int index = Ledger.OwnedAt(Ledger.OwnedCount - 1);
            bool behind = Ledger.IsBehindHide(index);
            Suppression.Restore(index);
            if (behind)
            {
                Behind.Requeue(index, cache, generation);
                if (!Behind.IsQueued(index))
                    behindHandBack(index);
            }
        }
        Shadows.RestoreSiblings();
        DisabledLods.RequeueRestored();
    }

    #endregion
}
