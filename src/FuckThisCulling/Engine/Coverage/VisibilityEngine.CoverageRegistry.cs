using System;
using System.Diagnostics;
using EFT.Interactive;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    // The CPU composition root. Slot identity, the query boxes, the proof state and the slot lifecycle live in its components.
    private readonly EngineCore _core;
    private RendererRegistry Registry => _core.Registry;
    private QueryBoxes Boxes => _core.Boxes;
    private PacketGuards Guards => _core.Guards;
    private CandidateTable Candidates => _core.Candidates;
    private HideQueue HideQueue => _core.HideQueue;
    private SuppressionLedger Ledger => _core.Ledger;
    private GateHoldTable GateHolds => _core.GateHolds;
    private HeldMask HeldMask => _core.HeldMask;
    private AuditLanes AuditLanes => _core.AuditLanes;
    private DisabledLodController DisabledLods => _core.DisabledLods;
    private ShadowProxyController Shadows => _core.Shadows;
    private TinyHoleStability TinyHoleStability => _core.TinyHoleStability;
    private PcFollowLanes PcFollow => _core.PcFollow;
    private BehindHides Behind => _core.Behind;
    private GateHoldTracker GateHoldTracker => _core.GateHoldTracker;
    private RendererSuppression Suppression => _core.Suppression;
    private HideScheduler Scheduler => _core.Scheduler;
    private ConfirmationPolicy Confirmation => _core.Confirmation;
    private ResultConsumer Consumer => _core.Consumer;
    private SlotLifecycle Lifecycle => _core.Lifecycle;
    private CoverageAudit Audit => _core.Audit;
    private CoverageLifecycle _coverageLifecycle;
    private int _coverageFrame = -1;
    internal double CoverageMs => Lifecycle.CoverageMs;
    internal long CoverageInvalidations => Lifecycle.CoverageInvalidations;
    internal long CoverageRestorations => Lifecycle.CoverageRestorations;
    internal long DynamicCapacityDrops => Registry.DynamicCapacityDrops;
    internal int OwnerLookupScans => Registry.OwnerLookupScans;
    internal int DynamicCount => Registry.DynamicCount;
    internal int AuditedDynamicCount => AuditLanes.AuditCount;
    internal bool NativeGlassActive => Lifecycle.NativeGlassActive;
    internal int ActiveDetailPolicy => Boxes.Coverage.DetailMode;
    internal Vector2 DetailDisplayPixels => Boxes.Coverage.DetailOutputSize;

    private void AddCandidate(MeshRenderer renderer, MeshFilter filter, Material[] materials)
    {
        if (Registry.IsScanned(renderer))
            return;
        AddPreparedCandidate(new RendererRegistry.Candidate(renderer, filter, materials, PreparationWalker.AncestorContext.Above(renderer.transform).ToOwners()));
    }

    internal void AddPreparedCandidate(RendererRegistry.Candidate candidate) => Lifecycle.AddPreparedCandidate(candidate);

    private void InitializeCoverage()
    {
        var work = InitializeCoverageSteps(false);
        while (work.MoveNext())
        {
        }
    }

    private System.Collections.IEnumerator InitializeCoverageSteps(bool prepared)
    {
        Boxes.Capture(QueryBoxes.CoverageCapture.Capture(_settings, _host.Mode, _preparing, _pipeline.DetailDisplaySize()));
        Lifecycle.CaptureNativeGlass();
        if (!prepared && (_preparing || _host.Mode == TestMode.D) && _settings.CullLoot.Value)
            foreach (var loot in Resources.FindObjectsOfTypeAll<LootItem>())
                if (PcGeometryGate.SceneObject(loot) && loot.gameObject.activeInHierarchy && loot.GetComponentInParent<EFT.Player>(true) == null)
                    Walk(loot.transform, false);
        // Match the original static-before-dynamic ordering without sorting,
        // allocating a second registry or making an unbudgeted bulk copy.
        int left = 0;
        int right = Registry.Count - 1;
        while (left < right)
        {
            if (!Registry.IsDynamic(left))
                left++;
            else if (Registry.IsDynamic(right))
                right--;
            else
            {
                Registry.Swap(left, right);
                AuditLanes.SwapStaged(left, right);
                left++;
                right--;
            }
            yield return null;
        }
        for (int i = 0; i < Registry.Count; i++)
        {
            if (Registry.IndexStaged(i))
                Lifecycle.SyncCoverageAudit(i);
            yield return null;
        }
        Registry.Open();
        if (!_preparing && _host.Mode == TestMode.D)
            _coverageLifecycle = new CoverageLifecycle(BeforeOwnerMutation, AfterOwnerMutation, Fail);
    }

    private void BeforeOwnerMutation(Component owner, bool retire)
    {
        if (_disposed)
            return;
        Lifecycle.BeforeOwnerMutation(owner, retire);
    }

    private void AfterOwnerMutation(Component owner, bool initialized)
    {
        if (_disposed)
            return;
        Lifecycle.AfterOwnerMutation(owner, initialized);
    }

    private void RefreshCoverage()
    {
        AttachAuditPopulation(Metrics);
        _auditStudy?.Batch();
        _coverageLifecycle?.ReportMutations(_host);
        long start = Stopwatch.GetTimestamp();
        if (_coverageFrame != Time.frameCount)
        {
            _coverageFrame = Time.frameCount;
            Lifecycle.BeginCoverageFrame();
            Audit.BeginFrame();
        }
        Lifecycle.BeginCoveragePass();
        try
        {
            Lifecycle.SyncNativeGlass();
            if (!Frozen)
                Lifecycle.DrainOwnerQueue();
            // Hook-covered loot/doors/windows never enter this audit list:
            // they retain cached bounds until a native lifecycle mutation.
            // Only unrecognized entries have a bounded fallback audit.
            // A queued hide still checks its actual geometry before writing.
            Audit.Refresh();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            Lifecycle.RecordCoverageTime(start);
        }
    }
}
