using System;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The only engine writer of <c>renderer.enabled</c>, <c>forceRenderingOff</c> and <c>shadowCastingMode</c> for Hi-Z hides: the hide and restore transitions
/// of one renderer slot and the startup claims of Perfect Culling hidden renderers. Every transition is one method whose step order is the order the
/// engine ran before the extraction, because the held mask, the disabled-LOD controller, the shadow policy and the audit lanes each read the state the
/// previous step left.
/// </summary>
/// <remarks>
/// <para>
/// The component holds the <see cref="SuppressionLedger.Writer"/> of the engine's ledger, so no other component can change a baseline, the ownership flag or
/// the owned set. A restore writes a property only while it still bears the value this component applied (another owner's change is relinquished), and the
/// disabled-LOD group of a member is re-enabled before any renderer write of its restore. Every native write is followed by
/// <see cref="NativeWriteTrace.Record"/>. The caller owns budgets, proof and queue state; this component never reads them except for the queue-age metric.
/// Main thread only.
/// </para>
/// </remarks>
internal sealed class RendererSuppression
{
    #region Construction

    private readonly PluginSettings _settings;
    // Null when the engine runs without a PC gate: nothing is startup-claimed and no hide uses PC's own disable mechanism.
    private readonly PcGeometryGate _gate;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly CandidateTable _candidates;
    private readonly HideQueue _hideQueue;
    private readonly SuppressionLedger _ledger;
    private readonly SuppressionLedger.Writer _writer;
    private readonly HeldMask _heldMask;
    private readonly AuditLanes _auditLanes;
    private readonly DisabledLodController _lods;
    private readonly ShadowProxyController _shadows;
    private readonly GateHoldTracker _gateHolds;
    // Bound by the engine when the staged allocation creates the delta cache; null before, which leaves its ownership mirror untouched.
    private VisibilityDeltaCache _deltaCache;
    // Bound only while an audit-population study is recording; null otherwise.
    private IAuditStudyObserver _auditObserver;
    private long _stateWrites;
    private long _hideTransitions;
    private long _restoreTransitions;
    private long _behindRevealedTotal;

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    /// <summary>Creates the component. It owns no per-slot state: every flag and baseline lives in <paramref name="ledger"/>.</summary>
    /// <param name="settings">The plugin settings; the preserved-shadow radius is read live by the startup claim.</param>
    /// <param name="gate">The Perfect Culling gate whose <c>CanDisable</c> picks the hide flavour and whose claims seed the startup hides; null where no gate exists.</param>
    /// <param name="registry">The slot registry the renderers are resolved through.</param>
    /// <param name="boxes">The query boxes; a startup claim needs the slot's box valid.</param>
    /// <param name="candidates">The proof table; a startup claim admits the slot and a restore of raw state 3 withdraws the admission.</param>
    /// <param name="hideQueue">The hide queue whose enqueue stamp feeds the queue-age metric of an applied hide.</param>
    /// <param name="ledger">The ledger; read here, mutated only through <paramref name="writer"/>.</param>
    /// <param name="writer">The only writer of <paramref name="ledger"/>; stored in this component's one field.</param>
    /// <param name="heldMask">The held/hidden GPU mirror synced after every ownership change.</param>
    /// <param name="auditLanes">The audit lanes synced after every ownership change.</param>
    /// <param name="lods">The disabled-LOD controller told about every ownership change before it can matter to a renderer write.</param>
    /// <param name="shadows">The shadow policy: the preserve-shadow decision and the group inheritance of an ownership change.</param>
    /// <param name="gateHolds">The gate-hold tracker; a claimed gate-held member's hold is released when the engine takes ownership.</param>
    internal RendererSuppression(PluginSettings settings, PcGeometryGate gate, RendererRegistry registry, QueryBoxes boxes, CandidateTable candidates, HideQueue hideQueue,
        SuppressionLedger ledger, SuppressionLedger.Writer writer, HeldMask heldMask, AuditLanes auditLanes, DisabledLodController lods, ShadowProxyController shadows,
        GateHoldTracker gateHolds)
    {
        _settings = settings;
        _gate = gate;
        _registry = registry;
        _boxes = boxes;
        _candidates = candidates;
        _hideQueue = hideQueue;
        _ledger = ledger;
        _writer = writer;
        _heldMask = heldMask;
        _auditLanes = auditLanes;
        _lods = lods;
        _shadows = shadows;
        _gateHolds = gateHolds;
    }

    /// <summary>Binds the engine's delta cache, whose ownership mirror every hide and restore updates. Called where the cache is created.</summary>
    /// <param name="cache">The delta cache.</param>
    internal void AttachDeltaCache(VisibilityDeltaCache cache) => _deltaCache = cache;

    /// <summary>
    /// Binds or unbinds the audit-population observer: it receives <see cref="IAuditStudyObserver.Change"/> with kind 5 after a hide and 6 after a restore, at the
    /// step the transition contract places the audit-study change event.
    /// </summary>
    /// <param name="observer">The observer while a study records; null when none does.</param>
    internal void BindAuditObserver(IAuditStudyObserver observer) => _auditObserver = observer;

    /// <summary>
    /// A slot reused by a different renderer starts like a new one: the ledger drops stale membership and zeroes the slot's record. The caller has already
    /// restored an owned slot before its registry version changed.
    /// </summary>
    /// <param name="slot">The reused slot.</param>
    internal void ResetSlot(int slot) => _writer.ResetSlot(slot);

    #endregion

    #region Counters

    /// <summary>Native renderer writes made by this component (hides, restores and startup claims); the shadow policy counts its own.</summary>
    internal long StateWrites => _stateWrites;

    /// <summary>Hide transitions applied, including startup claims.</summary>
    internal long HideTransitions => _hideTransitions;

    /// <summary>Restore transitions applied.</summary>
    internal long RestoreTransitions => _restoreTransitions;

    /// <summary>Behind hides ended by a restore since the component was created.</summary>
    internal long BehindRevealedTotal => _behindRevealedTotal;

    #endregion

    #region Hide

    /// <summary>
    /// Hides the slot's renderer: <c>ShadowsOnly</c> when its shadows are preserved, <c>enabled=false</c> for a PC detail the gate can disable, else
    /// <c>forceRenderingOff</c>. Refused (no write) when the slot is already owned, the renderer is missing, disabled, force-off or inactive.
    /// </summary>
    /// <param name="slot">A registered slot.</param>
    /// <param name="kind">Why the slot is hidden. A behind hide is recorded before the held mask syncs, so the held-glimpse bit never covers a hide without
    /// occlusion proof, and joins the behind-hidden set once the transition completed.</param>
    /// <returns>Whether the slot is now owned.</returns>
    internal bool Hide(int slot, HideKind kind)
    {
        var r = _registry.Renderer(slot);
        if (_ledger.IsOwned(slot) || r == null || !r.enabled || r.forceRenderingOff || !(_registry.GameObject(slot) ?? r.gameObject).activeInHierarchy)
            return _ledger.IsOwned(slot);
        _writer.CaptureBaseline(slot, r.shadowCastingMode);
        // The group flag (inRadius) follows the radius alone; the renderer itself converts to ShadowsOnly only when its original mode casts.
        bool inRadius = _shadows.InRadius(slot, false);
        bool keep = inRadius && ShadowProxyController.CastsShadow(_ledger.OldShadow(slot));
        if (keep)
        {
            _writer.SetAppliedShadow(slot, ShadowCastingMode.ShadowsOnly);
            r.shadowCastingMode = _ledger.AppliedShadow(slot);
            NativeWriteTrace.Record(r, NativeWriteTrace.ShadowCastingMode, (int)_ledger.AppliedShadow(slot));
        }
        // PC details that nothing else re-enables hide with PC's own mechanism (enabled=false leaves Unity's cull scene);
        // everything else (loot, panes, movables, ShadowsOnly-preserved details) keeps forceRenderingOff/ShadowsOnly.
        else if (_registry.IsPc(slot) && _gate != null && _gate.CanDisable(r))
        {
            _writer.SetAppliedShadow(slot, _ledger.OldShadow(slot));
            r.enabled = false;
            NativeWriteTrace.Record(r, NativeWriteTrace.RendererEnabled, 0);
            _writer.SetDisabledHide(slot, true);
        }
        else
        {
            _writer.SetAppliedShadow(slot, _ledger.OldShadow(slot));
            r.forceRenderingOff = true;
            NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 1);
        }
        _stateWrites++;
        _writer.SetOwned(slot, true);
        _writer.SetHideKind(slot, kind);
        _heldMask.Sync(slot);
        _deltaCache?.SetOwned(slot, true);
        _deltaCache?.SetBehindHidden(slot, kind == HideKind.Behind);
        _writer.AddOwned(slot);
        _writer.IncrementSuppressed(_registry.Kind(slot));
        _hideTransitions++;
        LodOwnerChanged(slot, true);
        _auditObserver?.Change(slot, 5);
        Metrics?.Add(RuntimeMetrics.Counter.HideApplied);
        _hideQueue.RecordQueueAge(slot, true);
        _shadows.OwnershipChanged(slot, true, inRadius);
        _auditLanes.Sync(slot);
        if (kind == HideKind.Behind)
            _writer.AddBehindHidden(slot);
        return true;
    }

    #endregion

    #region Restore

    /// <summary>
    /// Ends the engine's hide of the slot: the disabled-LOD group is re-enabled first, then each property is written back only while it still bears the
    /// value this component applied. Does nothing for an unowned slot.
    /// </summary>
    /// <param name="slot">A registered slot.</param>
    internal void Restore(int slot)
    {
        if (!_ledger.IsOwned(slot))
            return;
        if (_ledger.IsBehindHide(slot))
            EndBehindHide(slot);
        LodOwnerChanged(slot, false);
        var r = _registry.Renderer(slot);
        if (r != null)
        {
            RestoreStartupFlags(slot, r);
            // Relinquish a property if another owner has changed it in the meantime.
            // The ledger terms come first: a hide that kept the shadow mode (applied == old, every non-ShadowsOnly hide) skips the native getter.
            var appliedShadow = _ledger.AppliedShadow(slot);
            var oldShadow = _ledger.OldShadow(slot);
            if (appliedShadow != oldShadow && r.shadowCastingMode == appliedShadow)
            {
                r.shadowCastingMode = oldShadow;
                NativeWriteTrace.Record(r, NativeWriteTrace.ShadowCastingMode, (int)oldShadow);
                _stateWrites++;
            }
            // A disabled hide never wrote forceRenderingOff; undo only our own enabled=false, relinquish if someone re-enabled it.
            if (_ledger.DisabledHide(slot))
            {
                if (!r.enabled)
                {
                    r.enabled = true;
                    NativeWriteTrace.Record(r, NativeWriteTrace.RendererEnabled, 1);
                    _stateWrites++;
                }
            }
            else if (!_ledger.OldForce(slot) && appliedShadow == oldShadow && r.forceRenderingOff)
            {
                r.forceRenderingOff = false;
                NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 0);
                _stateWrites++;
            }
        }
        _writer.SetDisabledHide(slot, false);
        _writer.SetOwned(slot, false);
        _heldMask.Sync(slot);
        _auditObserver?.Change(slot, 6);
        _shadows.OwnershipChanged(slot, false, false);
        if (_deltaCache != null && _deltaCache.GetRawState(slot) == 3)
            _candidates.SetAdmitted(slot, false);
        _deltaCache?.SetOwned(slot, false);
        _writer.DecrementSuppressed(_registry.Kind(slot));
        _restoreTransitions++;
        _writer.RemoveOwned(slot);
        _auditLanes.Sync(slot);
    }

    // Called by Restore for every ownership end of a behind hide.
    private void EndBehindHide(int slot)
    {
        _writer.SetHideKind(slot, HideKind.Proven);
        _writer.RemoveBehindHidden(slot);
        _deltaCache?.SetBehindHidden(slot, false);
        _behindRevealedTotal++;
        Metrics?.Add(RuntimeMetrics.Counter.BehindRevealed);
    }

    #endregion

    #region Shadow conversion

    /// <summary>
    /// Moves an owned slot between "its shadow is kept" and "hidden completely", as the preserved-shadow sweep needs when the camera crosses the radius. The
    /// slot's group flag (<see cref="ShadowProxyController.KeptChanged"/>) always follows <paramref name="keep"/>, so linked proxies and PC shadow LODs track the
    /// radius whatever the detail's own shadow mode is. The renderer itself converts between a full hide and <c>ShadowsOnly</c> only when its original shadow
    /// mode casts and nobody else changed the hide or the mode since this component applied it; otherwise no native write happens and the slot is relinquished
    /// (<see cref="Restore"/> then writes only what still bears the applied value).
    /// </summary>
    /// <param name="slot">A registered slot.</param>
    /// <param name="keep">True to keep the shadow (inside the radius); false to drop it again.</param>
    /// <returns>Whether the slot's kept state changed.</returns>
    internal bool SetShadowKept(int slot, bool keep)
    {
        if (!_ledger.IsOwned(slot) || _shadows.IsKept(slot) == keep)
            return false;
        var r = _registry.Renderer(slot);
        bool converted = r != null && (keep ? KeepShadow(slot, r) : DropShadow(slot, r));
        if (!converted)
            _shadows.KeptChanged(slot, keep);
        return true;
    }

    // Full hide -> ShadowsOnly. The disabled LOD group is re-enabled before the member can draw (a ShadowsOnly member counts as drawing for its group), and
    // the shadow mode changes before enabled/forceRenderingOff are cleared, so colour is never exposed, not even transiently.
    private bool KeepShadow(int slot, MeshRenderer r)
    {
        var original = _ledger.OldShadow(slot);
        if (!ShadowProxyController.CastsShadow(original))
            return false;
        bool disabledHide = _ledger.DisabledHide(slot);
        bool startupDisabled = _ledger.StartupDisabled(slot);
        bool startupForced = _ledger.StartupForced(slot);
        bool enabledOurs = !r.enabled && (disabledHide || startupDisabled);
        bool forcedOurs = r.forceRenderingOff && (startupForced || !disabledHide);
        // Nothing of ours left to undo, a hide of another owner would keep the member from drawing anyway, or the mode was changed: relinquish.
        if (!(enabledOurs || forcedOurs) || !(r.enabled || enabledOurs) || r.forceRenderingOff && !forcedOurs || r.shadowCastingMode != original)
            return false;
        _lods.MemberShadowChanged(slot, true);
        _writer.SetAppliedShadow(slot, ShadowCastingMode.ShadowsOnly);
        r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
        NativeWriteTrace.Record(r, NativeWriteTrace.ShadowCastingMode, (int)ShadowCastingMode.ShadowsOnly);
        _stateWrites++;
        if (enabledOurs)
        {
            r.enabled = true;
            NativeWriteTrace.Record(r, NativeWriteTrace.RendererEnabled, 1);
            _stateWrites++;
        }
        if (forcedOurs)
        {
            r.forceRenderingOff = false;
            NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 0);
            _stateWrites++;
        }
        _writer.SetDisabledHide(slot, false);
        _writer.SetStartupDisabled(slot, false);
        _writer.SetStartupForced(slot, false);
        _shadows.KeptChanged(slot, true);
        return true;
    }

    // ShadowsOnly -> full hide, with the flavour Hide picks. Colour never draws here: the hide is written before the original shadow mode comes back.
    private bool DropShadow(int slot, MeshRenderer r)
    {
        // Another owner hid it or changed the mode since the shadow was kept: relinquish.
        if (!r.enabled || r.forceRenderingOff || r.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
            return false;
        if (_registry.IsPc(slot) && _gate != null && _gate.CanDisable(r))
        {
            r.enabled = false;
            NativeWriteTrace.Record(r, NativeWriteTrace.RendererEnabled, 0);
            _writer.SetDisabledHide(slot, true);
        }
        else
        {
            r.forceRenderingOff = true;
            NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 1);
        }
        _stateWrites++;
        var original = _ledger.OldShadow(slot);
        r.shadowCastingMode = original;
        NativeWriteTrace.Record(r, NativeWriteTrace.ShadowCastingMode, (int)original);
        _stateWrites++;
        _writer.SetAppliedShadow(slot, original);
        _shadows.KeptChanged(slot, false);
        _lods.MemberShadowChanged(slot, false);
        return true;
    }

    #endregion

    #region Behind hides

    /// <summary>
    /// Proven occluded in view by the ordinary path: the hide stays, now as an ordinary hide (held while outside, held-glimpse rules apply). Does nothing
    /// for a slot that is not a behind hide.
    /// </summary>
    /// <param name="slot">A registered slot.</param>
    internal void ConvertBehindToProven(int slot)
    {
        if (!_ledger.IsBehindHide(slot))
            return;
        _writer.SetHideKind(slot, HideKind.Proven);
        _writer.RemoveBehindHidden(slot);
        _deltaCache?.SetBehindHidden(slot, false);
        _heldMask.Sync(slot);
    }

    /// <summary>
    /// Ends the hide of the newest behind-hidden slot: an owned slot is restored, a slot that lost its ownership leaves the set and returns to the proven
    /// kind. One iteration of the reveal-all loop, so the caller can run its own per-slot follow-up between iterations.
    /// </summary>
    /// <param name="slot">The slot that was revealed; -1 when the set was empty.</param>
    /// <returns>False when no behind-hidden slot remained.</returns>
    internal bool RevealNextBehind(out int slot)
    {
        if (_ledger.BehindHiddenCount <= 0)
        {
            slot = -1;
            return false;
        }
        slot = _ledger.BehindHiddenAt(_ledger.BehindHiddenCount - 1);
        if (_ledger.IsOwned(slot))
        {
            Restore(slot);
        }
        else if (_ledger.IsBehindHide(slot))
        {
            _writer.SetHideKind(slot, HideKind.Proven);
            _writer.RemoveBehindHidden(slot);
            _deltaCache?.SetBehindHidden(slot, false);
        }
        else
        {
            _writer.RemoveBehindHidden(slot);
        }

        return true;
    }

    #endregion

    #region Startup claims

    /// <summary>
    /// Claims a Perfect Culling hidden renderer for the engine: the slot becomes owned with the inherited native flags as its startup baseline, desired and
    /// admitted. Desired-invisible PC geometry is claimed only after the ordinary coverage/bounds gates accept it; the flags may be inherited from PC or
    /// written by the gate to get ahead of PC's switch queue, and the PC snapshot retains the exact pre-write native flags for exit/cancellation.
    /// Eligible visible details are released to ordinary Hi-Z ownership instead. Does nothing without a gate, for an owned slot or without a valid box.
    /// </summary>
    /// <param name="slot">A registered slot.</param>
    internal void SeedStartupVisibility(int slot)
    {
        var r = _registry.Renderer(slot);
        bool candidate = _registry.IsStartupCandidate(slot);
        _registry.SetStartupCandidate(slot, false);
        if (_gate == null || _ledger.IsOwned(slot) || _boxes.Valid(slot) != 1 || r == null)
            return;
        if (!(candidate && _gate.ClaimStartupHidden(r)))
        {
            var retained = _gate.Retained;
            // A renderer without PC history is never live, so neither call below could claim or adopt anything.
            if (retained.HistoryAt(ref _registry.RetainedHandle(slot), r) == null)
                return;
            if (!retained.ClaimRetainedHidden(r))
            {
                // Eligible visible details enter ordinary Hi-Z ownership, not retained PC control.
                retained.ReleaseRetainedVisible(r);
                return;
            }
        }
        _writer.SetStartupDisabled(slot, !r.enabled);
        _writer.SetStartupForced(slot, r.forceRenderingOff);
        _writer.CaptureBaseline(slot, r.shadowCastingMode);
        bool inRadius = _shadows.InRadius(slot, false);
        bool keep = inRadius && ShadowProxyController.CastsShadow(_ledger.OldShadow(slot));
        _writer.SetDisabledHide(slot, false);
        _writer.SetAppliedShadow(slot, _ledger.OldShadow(slot));
        _writer.SetOwned(slot, true);
        _heldMask.Sync(slot);
        _writer.AddOwned(slot);
        LodOwnerChanged(slot, true);
        _deltaCache?.SetOwned(slot, true);
        _shadows.OwnershipChanged(slot, true, inRadius);
        if (_candidates.AddDesired(slot))
        {
            _heldMask.Sync(slot);
            _auditLanes.Sync(slot);
        }
        _candidates.SetAdmitted(slot, true);
        _writer.IncrementSuppressed(_registry.Kind(slot));
        _hideTransitions++;
        _writer.IncrementStartupSuppressed();
        if (keep)
        {
            // A claimed gate-held member can already sit in a disabled group: re-enable it before the member can draw shadows.
            _lods.ReleaseSlot(slot);
            // Hide colour first. Enabling an inherited disabled renderer must
            // never expose colour, even transiently during the handoff.
            _writer.SetAppliedShadow(slot, ShadowCastingMode.ShadowsOnly);
            if (r.shadowCastingMode != _ledger.AppliedShadow(slot))
            {
                r.shadowCastingMode = _ledger.AppliedShadow(slot);
                NativeWriteTrace.Record(r, NativeWriteTrace.ShadowCastingMode, (int)_ledger.AppliedShadow(slot));
                _stateWrites++;
            }
            if (_ledger.StartupDisabled(slot))
            {
                r.enabled = true;
                NativeWriteTrace.Record(r, NativeWriteTrace.RendererEnabled, 1);
                _stateWrites++;
                _writer.SetStartupDisabled(slot, false);
            }
            if (_ledger.StartupForced(slot))
            {
                r.forceRenderingOff = false;
                NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 0);
                _stateWrites++;
                _writer.SetStartupForced(slot, false);
            }
        }
        else if (_shadows.RadiusActive && !r.forceRenderingOff)
        {
            r.forceRenderingOff = true;
            NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 1);
            _stateWrites++;
        }
    }

    private void RestoreStartupFlags(int slot, MeshRenderer r)
    {
        bool startupDisabled = _ledger.StartupDisabled(slot);
        bool startupForced = _ledger.StartupForced(slot);
        // With neither startup flag set both relinquish arguments are false, which RelinquishRetainedStartupFlags ignores, so the dictionary lookup
        // and both native getters are skipped.
        if (startupDisabled || startupForced)
        {
            // Each native flag is read once, before any write below (the relinquish call writes no renderer state).
            bool enabledNow = startupDisabled && r.enabled;
            bool forcedNow = startupForced && r.forceRenderingOff;
            // As with ordinary HiZ ownership, only undo properties still bearing
            // our hidden value. Another writer changing a flag relinquishes it.
            _gate?.Retained.RelinquishRetainedStartupFlags(r, enabledNow, startupForced && !forcedNow);
            if (startupDisabled && !enabledNow)
            {
                r.enabled = true;
                NativeWriteTrace.Record(r, NativeWriteTrace.RendererEnabled, 1);
                _stateWrites++;
            }
            if (forcedNow)
            {
                r.forceRenderingOff = false;
                NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 0);
                _stateWrites++;
            }
        }
        _writer.SetStartupDisabled(slot, false);
        _writer.SetStartupForced(slot, false);
    }

    #endregion

    #region Disabled-LOD hand-over

    // Called on every owned transition. owned=false precedes any renderer flag write of the Restore path.
    private void LodOwnerChanged(int slot, bool owned)
    {
        // Gate -> engine transfer (ClaimRetainedHidden): the member stays counted hidden exactly once, only its owner changes.
        bool flagged = owned && _gateHolds.ReleaseIfHeld(slot);
        _lods.OwnerChanged(slot, owned, flagged);
    }

    #endregion
}
