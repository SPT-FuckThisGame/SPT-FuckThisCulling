using System;
using System.Diagnostics;
using EFT.Interactive;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    // The CPU composition root. Slot identity, the query boxes, the proof state and the slot lifecycle live in its components.
    private readonly EngineCore _core;
    private RendererRegistry Registry => _core.Registry;
    private QueryBoxes Boxes => _core.Boxes;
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
        Boxes.Capture(QueryBoxes.CoverageCapture.Capture(_settings, _host.Mode, _preparing, DetailDisplaySize()));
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

    private void FlushBounds()
    {
        var stats = Boxes.Flush(_bounds, _axesBounds);
        if (stats.Entries == 0)
            return;
        var metrics = Metrics;
        metrics?.Add(RuntimeMetrics.Counter.DirtyBoundsEntries, stats.Entries);
        metrics?.Add(RuntimeMetrics.Counter.BoundsUploadRanges, stats.Ranges);
        metrics?.Add(RuntimeMetrics.Counter.BoundsUploadElements, stats.Elements);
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

    private void ValidateCoverageResult(Slot slot)
    {
        if (slot.coverageRecorded)
        {
            // Mutations mark all captured packets synchronously, including
            // busy readbacks and retained data. No full dynamic sweep.
            foreach (int index in slot.invalidatedEntries)
                GuardCoverageLane(slot, index);
            return;
        }
        // Legacy isolated fixtures construct versioned packets directly.
        for (int position = 0; position < Registry.DynamicCount; position++)
        {
            int index = Registry.DynamicSlot(position);
            if (slot.entryVersions != null && slot.entryVersions[index] == Registry.Version(index))
                continue;
            GuardCoverageLane(slot, index);
        }
    }

    private void GuardCoverageLane(Slot slot, int index)
    {
        int word = 4 + index / 4;
        int shift = (index & 3) * 8;
        if (word >= slot.data.Length)
            return;
        slot.data[word] = (slot.data[word] & ~(255u << shift)) | ((22u << 2 | 2u) << shift);
    }

    private void InvalidateCoveragePackets(int index)
    {
        if (_slots == null)
            return;
        foreach (var slot in _slots)
            if (slot != null && slot.coverageRecorded)
                slot.invalidatedEntries.Add(index);
    }

    private void SnapshotCoverage(Slot slot)
    {
        slot.invalidatedEntries.Clear();
        slot.coverageRecorded = true;
        // Version snapshots are diagnostic-only. Normal gameplay neither
        // walks dynamicEntries here nor allocates a version array.
        slot.versionSnapshotValid = _trace != null;
        if (!slot.versionSnapshotValid)
            return;
        if (slot.entryVersions == null)
            slot.entryVersions = new int[Boxes.Capacity];
        for (int position = 0; position < Registry.DynamicCount; position++)
        {
            int index = Registry.DynamicSlot(position);
            slot.entryVersions[index] = Registry.Version(index);
        }
    }
}
