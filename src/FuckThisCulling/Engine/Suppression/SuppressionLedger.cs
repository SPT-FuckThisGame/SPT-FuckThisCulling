using System;
using System.Runtime.CompilerServices;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// The engine's record of the renderers it hides: which slots it owns, the exact native baselines it must restore, and the counters derived from them.
/// Slots are registry slot indices; the ledger never stores a renderer reference. A slot reused by another renderer starts from
/// <see cref="Writer.ResetSlot"/>, and the engine restores an owned slot before its registry version changes.
/// </summary>
/// <remarks>
/// Reads are public to the engine. Every mutation goes through the single <see cref="Writer"/> that <see cref="Create"/> hands out, so corrupting the
/// baselines (and with them the native renderer state restored on exit) needs the capability, not just a reference to the ledger.
/// Storage is private and every read returns a value. <see cref="RendererSuppression"/>, the writer's only holder, mutates it at the statement positions
/// the former per-entry fields were written at, so a flag and its set membership can differ between the two calls that Hide and Restore make.
/// </remarks>
internal sealed class SuppressionLedger
{
    /// <summary>Per-slot record: the ownership flag, the native baselines to restore and the startup-claim flags.</summary>
    private struct Claim
    {
        /// <summary>Whether the engine owns the slot's hide; set and cleared through <see cref="Writer.SetOwned"/>.</summary>
        internal bool owned;

        /// <summary>The <c>forceRenderingOff</c> baseline captured when the engine took ownership; always false for a claimed renderer.</summary>
        internal bool oldForce;

        /// <summary>
        /// This owned hide was applied by writing <c>enabled=false</c> (PC detail with no other enabled writer), which removes the renderer from Unity's cull
        /// scene, unlike <c>forceRenderingOff</c>.
        /// </summary>
        internal bool disabledHide;

        /// <summary>Why the slot is hidden.</summary>
        internal HideKind hideKind;

        /// <summary>The startup claim still holds the renderer's inherited <c>enabled=false</c> and must undo it.</summary>
        internal bool startupDisabled;

        /// <summary>The startup claim still holds the renderer's inherited <c>forceRenderingOff=true</c> and must undo it.</summary>
        internal bool startupForced;

        /// <summary>The shadow casting mode the renderer had before the engine changed it.</summary>
        internal ShadowCastingMode oldShadow;

        /// <summary>The shadow casting mode the engine last applied.</summary>
        internal ShadowCastingMode appliedShadow;
    }

    private Claim[] _claims = [];
    // Insertion order with tail-swap removal: the exact order of the owned list this replaces. Hide and the startup claim add; Restore removes.
    private readonly DenseSlotSet _owned = new(0);
    // Owned slots held by an off-screen behind hide. Removal of an absent slot is a no-op, which is the identity check the former index list made.
    private readonly DenseSlotSet _behindHidden = new(0);
    private readonly int[] _suppressed = new int[3];
    private int _startupSuppressed;
    private bool _writerIssued;

    private SuppressionLedger()
    {
    }

    /// <summary>
    /// Creates the ledger and the one <see cref="Writer"/> that can mutate it.
    /// </summary>
    /// <param name="capacity">Initial slot capacity; <see cref="Allocate"/> grows it once the registry capacity is known.</param>
    /// <param name="writer">The mutation capability for the returned ledger. The caller must hand it to exactly one holder.</param>
    /// <returns>The ledger.</returns>
    internal static SuppressionLedger Create(int capacity, out Writer writer)
    {
        var ledger = new SuppressionLedger();
        ledger.Allocate(capacity);
        writer = new Writer(ledger);
        return ledger;
    }

    #region Sizing

    /// <summary>The number of slots the ledger holds state for.</summary>
    internal int Capacity => _claims.Length;

    /// <summary>
    /// Grows the ledger to the registry's slot capacity. Capacity only grows; existing state and set order are kept.
    /// </summary>
    /// <param name="capacity">The sealed slot capacity.</param>
    internal void Allocate(int capacity)
    {
        if (capacity <= _claims.Length)
            return;
        Array.Resize(ref _claims, capacity);
        _owned.EnsureCapacity(capacity);
        _behindHidden.EnsureCapacity(capacity);
    }

    #endregion

    #region Ownership

    /// <summary>Whether the engine owns the slot's hide (the flag, not the set position).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsOwned(int slot) => _claims[slot].owned;

    /// <summary>The number of slots in the owned set.</summary>
    internal int OwnedCount => _owned.Count;

    /// <summary>The owned slot at a position of the owned set (insertion order with tail-swap removal).</summary>
    /// <param name="position">A position below <see cref="OwnedCount"/>.</param>
    internal int OwnedAt(int position) => _owned.At(position);

    /// <summary>The number of owned slots of a renderer kind (mesh, tree, pane).</summary>
    /// <param name="kind">The registry kind, 0 to 2.</param>
    internal int SuppressedCount(int kind) => _suppressed[kind];

    /// <summary>The number of slots claimed by the startup seed since the ledger was created. Never decreases.</summary>
    internal int StartupSuppressed => _startupSuppressed;

    #endregion

    #region Native baselines

    /// <summary>The <c>forceRenderingOff</c> value captured as the baseline when the engine took ownership; the engine only claims renderers where it is false.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool OldForce(int slot) => _claims[slot].oldForce;

    /// <summary>The renderer's shadow casting mode before the engine changed it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ShadowCastingMode OldShadow(int slot) => _claims[slot].oldShadow;

    /// <summary>The shadow casting mode the engine last applied; restoring relinquishes it when another writer changed the mode since.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ShadowCastingMode AppliedShadow(int slot) => _claims[slot].appliedShadow;

    /// <summary>Whether the owned hide was applied by writing <c>enabled=false</c> instead of <c>forceRenderingOff</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool DisabledHide(int slot) => _claims[slot].disabledHide;

    /// <summary>Whether the startup claim still holds the renderer's <c>enabled=false</c> that it inherited and must undo.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool StartupDisabled(int slot) => _claims[slot].startupDisabled;

    /// <summary>Whether the startup claim still holds the renderer's <c>forceRenderingOff=true</c> that it inherited and must undo.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool StartupForced(int slot) => _claims[slot].startupForced;

    #endregion

    #region Behind hides

    /// <summary>Why the slot is hidden. <see cref="HideKind.Behind"/> is also set while a behind hide is being applied, before the slot is owned.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal HideKind HideKindOf(int slot) => _claims[slot].hideKind;

    /// <summary>Whether the slot's hide is an off-screen behind hide.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsBehindHide(int slot) => _claims[slot].hideKind == HideKind.Behind;

    /// <summary>The number of owned slots held by a behind hide.</summary>
    internal int BehindHiddenCount => _behindHidden.Count;

    /// <summary>The behind-hidden slot at a position (insertion order with tail-swap removal).</summary>
    /// <param name="position">A position below <see cref="BehindHiddenCount"/>.</param>
    internal int BehindHiddenAt(int position) => _behindHidden.At(position);

    #endregion

    /// <summary>
    /// The only mutation path of a <see cref="SuppressionLedger"/>. There is one instance per ledger, handed out by
    /// <see cref="SuppressionLedger.Create"/>; its holder is <see cref="RendererSuppression"/>.
    /// </summary>
    internal sealed class Writer
    {
        private readonly SuppressionLedger _ledger;

        /// <summary>
        /// Binds the writer to its ledger. A nested type's private constructor is not reachable from <see cref="SuppressionLedger.Create"/>, so the
        /// one-writer rule is enforced here: the ledger issues exactly one writer, and <c>Create</c> (the only holder of a fresh ledger) takes it.
        /// </summary>
        /// <param name="ledger">The ledger this writer mutates; it must not have issued a writer yet.</param>
        /// <exception cref="InvalidOperationException">The ledger already issued its writer.</exception>
        internal Writer(SuppressionLedger ledger)
        {
            if (ledger._writerIssued)
                throw new InvalidOperationException("The ledger's writer was already issued.");
            ledger._writerIssued = true;
            _ledger = ledger;
        }

        #region Slot reuse

        /// <summary>
        /// A slot reused by a different renderer starts like a new one: every flag and baseline at its default and no set membership. The engine restores
        /// an owned slot before it retires, so this only drops stale membership; the per-kind counters belong to the restore.
        /// </summary>
        /// <param name="slot">The reused slot.</param>
        internal void ResetSlot(int slot)
        {
            _ledger._owned.Remove(slot);
            _ledger._behindHidden.Remove(slot);
            _ledger._claims[slot] = default;
        }

        #endregion

        #region Ownership

        /// <summary>Sets the ownership flag only. The set position is <see cref="AddOwned"/> / <see cref="RemoveOwned"/>, which the engine calls at its own statement positions.</summary>
        /// <param name="slot">The slot.</param>
        /// <param name="owned">The new flag.</param>
        internal void SetOwned(int slot, bool owned) => _ledger._claims[slot].owned = owned;

        /// <summary>Appends the slot to the owned set. No change when it is already a member.</summary>
        /// <param name="slot">The slot.</param>
        /// <returns><see langword="false"/> when the slot was already a member.</returns>
        internal bool AddOwned(int slot) => _ledger._owned.Add(slot);

        /// <summary>Removes the slot from the owned set by tail swap. No change when it is not a member.</summary>
        /// <param name="slot">The slot.</param>
        /// <returns><see langword="false"/> when the slot was not a member.</returns>
        internal bool RemoveOwned(int slot) => _ledger._owned.Remove(slot);

        /// <summary>Counts one more owned slot of the kind.</summary>
        /// <param name="kind">The registry kind, 0 to 2.</param>
        internal void IncrementSuppressed(int kind) => _ledger._suppressed[kind]++;

        /// <summary>Counts one fewer owned slot of the kind.</summary>
        /// <param name="kind">The registry kind, 0 to 2.</param>
        internal void DecrementSuppressed(int kind) => _ledger._suppressed[kind]--;

        /// <summary>Counts one more slot claimed by the startup seed.</summary>
        internal void IncrementStartupSuppressed() => _ledger._startupSuppressed++;

        #endregion

        #region Native baselines

        /// <summary>Records the shadow mode the renderer had before the hide, and that <c>forceRenderingOff</c> was not set.</summary>
        /// <param name="slot">The slot.</param>
        /// <param name="shadow">The renderer's current shadow casting mode.</param>
        internal void CaptureBaseline(int slot, ShadowCastingMode shadow)
        {
            ref var claim = ref _ledger._claims[slot];
            claim.oldForce = false;
            claim.oldShadow = shadow;
        }

        /// <summary>Records the shadow casting mode the engine applied (or left) on the renderer.</summary>
        /// <param name="slot">The slot.</param>
        /// <param name="shadow">The applied mode.</param>
        internal void SetAppliedShadow(int slot, ShadowCastingMode shadow) => _ledger._claims[slot].appliedShadow = shadow;

        /// <summary>Records whether the hide was applied with <c>enabled=false</c>.</summary>
        /// <param name="slot">The slot.</param>
        /// <param name="disabledHide">The new flag.</param>
        internal void SetDisabledHide(int slot, bool disabledHide) => _ledger._claims[slot].disabledHide = disabledHide;

        /// <summary>Records whether the startup claim inherited <c>enabled=false</c> and must undo it.</summary>
        /// <param name="slot">The slot.</param>
        /// <param name="startupDisabled">The new flag.</param>
        internal void SetStartupDisabled(int slot, bool startupDisabled) => _ledger._claims[slot].startupDisabled = startupDisabled;

        /// <summary>Records whether the startup claim inherited <c>forceRenderingOff=true</c> and must undo it.</summary>
        /// <param name="slot">The slot.</param>
        /// <param name="startupForced">The new flag.</param>
        internal void SetStartupForced(int slot, bool startupForced) => _ledger._claims[slot].startupForced = startupForced;

        #endregion

        #region Behind hides

        /// <summary>Records why the slot is hidden.</summary>
        /// <param name="slot">The slot.</param>
        /// <param name="kind">The hide kind.</param>
        internal void SetHideKind(int slot, HideKind kind) => _ledger._claims[slot].hideKind = kind;

        /// <summary>Appends the slot to the behind-hidden set. No change when it is already a member.</summary>
        /// <param name="slot">The slot.</param>
        /// <returns><see langword="false"/> when the slot was already a member.</returns>
        internal bool AddBehindHidden(int slot) => _ledger._behindHidden.Add(slot);

        /// <summary>Removes the slot from the behind-hidden set by tail swap. No change when it is not a member.</summary>
        /// <param name="slot">The slot.</param>
        /// <returns><see langword="false"/> when the slot was not a member.</returns>
        internal bool RemoveBehindHidden(int slot) => _ledger._behindHidden.Remove(slot);

        #endregion
    }
}
