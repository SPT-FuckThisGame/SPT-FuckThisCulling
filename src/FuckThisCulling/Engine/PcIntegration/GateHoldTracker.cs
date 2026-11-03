using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The engine's side of the Perfect Culling gate's own detail holds: the gate reports its hides and reveals through <see cref="IPcGateHoldObserver"/>, and
/// the tracker keeps <see cref="GateHoldTable"/>, the held mask and the disabled-LOD controller consistent with them. It also replays gate hides the
/// observer never saw (before the hooks were bound or before the entry was registered).
/// </summary>
/// <remarks>
/// <para>
/// The tracker holds the table's only <see cref="GateHoldTable.Writer"/>. Every hold or release is followed by <see cref="HeldMask.Sync"/> for the same
/// slot, and a release of a disabled-LOD member's group always precedes the release of its hold (<see cref="DetailDrawable"/>,
/// <see cref="AllDetailsDrawable"/>), because a disabled group draws every level of a drawable member. Registry reads, the ledger and the gate are read
/// only. Main thread only; the gate hooks never throw into the gate because the bound observer is exception-contained on the gate side.
/// </para>
/// </remarks>
internal sealed class GateHoldTracker : IPcGateHoldObserver
{
    #region Construction

    private readonly GateHoldTable _holds;
    private readonly GateHoldTable.Writer _writer;
    private readonly SuppressionLedger _ledger;
    private readonly RendererRegistry _registry;
    private readonly HeldMask _heldMask;
    private readonly DisabledLodController _lods;
    // Null when the engine runs without a PC gate: the catch-up never runs and no hook is ever bound.
    private readonly PcGeometryGate _gate;

    /// <summary>Creates the tracker. It owns no per-slot state of its own: every slot flag lives in <paramref name="holds"/>.</summary>
    /// <param name="holds">The hold table; read here, mutated only through <paramref name="writer"/>.</param>
    /// <param name="writer">The only writer of <paramref name="holds"/>; stored in this tracker's one field.</param>
    /// <param name="ledger">The suppression ledger; read-only, an owned slot is never gate-held.</param>
    /// <param name="registry">The slot registry the hooks resolve renderers through.</param>
    /// <param name="heldMask">The held/hidden GPU mirror synced after every hold change.</param>
    /// <param name="lods">The disabled-LOD controller whose groups count held members and are released before a reveal.</param>
    /// <param name="gate">The PC gate whose retained-detail query decides which hides the catch-up replays; null where no gate exists.</param>
    internal GateHoldTracker(GateHoldTable holds, GateHoldTable.Writer writer, SuppressionLedger ledger, RendererRegistry registry, HeldMask heldMask, DisabledLodController lods, PcGeometryGate gate)
    {
        _holds = holds;
        _writer = writer;
        _ledger = ledger;
        _registry = registry;
        _heldMask = heldMask;
        _lods = lods;
        _gate = gate;
    }

    #endregion

    #region Reads

    /// <summary>The number of registered entries the PC gate holds hidden, regardless of the disabled-LOD setting.</summary>
    internal int HeldCount => _holds.HeldCount;

    #endregion

    #region Gate hooks

    // Gate hook, AFTER the PC gate hid an unowned detail (startup-retained or uncertain follower): the member now counts as hidden for its
    // LODGroup and starts the dwell exactly like an engine-owned hide. Unregistered renderers are ignored; their group stays ineligible
    // because the controller's resolution requires every non-proxy member to be a registered entry.
    /// <inheritdoc />
    public void DetailHidden(Renderer renderer)
    {
        if (!(renderer is MeshRenderer mesh) || !_registry.TryGetSlot(mesh, out int index))
            return;
        if (_ledger.IsOwned(index) || _holds.IsHeld(index) || _registry.IsRetired(index))
            return;
        var lods = _lods;
        if (!lods.Enabled || !lods.IsResolved(index) && lods.ResolutionDeferred)
        {
            _writer.Hold(index);
            _heldMask.Sync(index);
            return;
        }
        if (!lods.ResolveForHold(index))
            return;
        _writer.Hold(index);
        _heldMask.Sync(index);
        lods.CountHeld(index);
    }

    // Gate hook, BEFORE the PC gate stops holding a detail hidden or makes it drawable (reveal, fail-open, relinquish, lifecycle release):
    // a disabled group draws every level of a drawable member, so the group is re-enabled first, exactly like Restore. Idempotent and
    // safe for details the gate never reported hidden.
    /// <inheritdoc />
    public void DetailDrawable(Renderer renderer)
    {
        if (!(renderer is MeshRenderer mesh) || !_registry.TryGetSlot(mesh, out int index))
            return;
        _lods.ReleaseSlot(index);
        if (!_holds.IsHeld(index))
            return;
        _writer.Release(index);
        _heldMask.Sync(index);
        _lods.GateHoldReleased(index);
    }

    // Gate hook, BEFORE gate Restore/teardown writes every baseline: every disabled group is re-enabled and the gate no longer counts.
    /// <inheritdoc />
    public void AllDetailsDrawable()
    {
        _lods.ReleaseAll();
        if (_holds.HeldCount == 0)
            return;
        for (int i = 0; i < _registry.Count; i++)
        {
            if (!_holds.IsHeld(i))
                continue;
            _writer.Release(i);
            _heldMask.Sync(i);
            _lods.GateHoldReleased(i);
        }
    }

    #endregion

    #region Engine transitions

    /// <summary>
    /// Releases the slot's gate hold when it has one: the engine claims the member (the hold transfers to an owned hide), or the slot is retired, rebound
    /// or reused. The caller releases the slot's LOD group itself, after this.
    /// </summary>
    /// <param name="slot">A registered slot.</param>
    /// <returns>Whether a hold was released.</returns>
    internal bool ReleaseIfHeld(int slot)
    {
        if (!_holds.IsHeld(slot))
            return false;
        _writer.Release(slot);
        _heldMask.Sync(slot);
        return true;
    }

    /// <summary>
    /// A slot reused by a different renderer starts unheld. The caller has already released a hold the old entry carried (<see cref="ReleaseIfHeld"/>).
    /// </summary>
    /// <param name="slot">The reused slot.</param>
    internal void ResetSlot(int slot) => _writer.ResetSlot(slot);

    #endregion

    #region Catch-up replay

    // Replays gate hides that happened before the hooks were bound or before the entry was registered, and counts owned or gate-held members that
    // were not resolved yet, once the shadow topology is final. Bounded per frame, idle otherwise.
    /// <summary>
    /// Runs one bounded step of the controller's catch-up pass: gate hides the observer never saw are held now, and every owned or held member the
    /// controller has not resolved yet is resolved and counted.
    /// </summary>
    internal void StepCatchup()
    {
        var lods = _lods;
        if (!lods.CatchupRunnable)
            return;
        int scanned = 0, resolved = 0;
        while (lods.NextCatchupSlot(scanned, resolved, out int index))
        {
            scanned++;
            var r = _registry.Renderer(index);
            if (_registry.IsRetired(index) || r == null)
                continue;
            if (_ledger.IsOwned(index) || _holds.IsHeld(index))
            {
                // Resolved owned/held members were counted by their transition event or by their group's creation.
                if (lods.IsResolved(index))
                    continue;
            }
            else
            {
                if (!_gate.Retained.HidesDetail(r))
                    continue;
                _writer.Hold(index);
                _heldMask.Sync(index);
            }
            if (!lods.IsResolved(index))
                resolved++;
            lods.CountHeld(index);
        }
        lods.EndCatchupStep();
    }

    #endregion
}
