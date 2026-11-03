using System;
using System.Runtime.CompilerServices;

namespace FuckThisCulling.Engine;

/// <summary>
/// The registered slots the Perfect Culling gate currently holds hidden with its own write (startup-retained seed, uncertain follower, suppressed proxy),
/// and their count. A held slot is counted like an owned hide for LOD-group and held-mask purposes, but the engine does not own the native state.
/// Slots are registry slot indices; the table never stores a renderer reference.
/// </summary>
/// <remarks>
/// Reads are public to the engine. Every mutation goes through the single <see cref="Writer"/> that <see cref="Create"/> hands out. The flag and the count
/// change together in <see cref="Writer.Hold"/> and <see cref="Writer.Release"/>, so <see cref="HeldCount"/> is the number of flagged slots as long as callers
/// only hold an unheld slot and only release a held one (the engine checks <see cref="IsHeld"/> first at every call site).
/// </remarks>
internal sealed class GateHoldTable
{
    private bool[] _held = [];
    private int _heldCount;
    private bool _writerIssued;

    private GateHoldTable()
    {
    }

    /// <summary>
    /// Creates the table and the one <see cref="Writer"/> that can mutate it.
    /// </summary>
    /// <param name="capacity">Initial slot capacity; <see cref="Allocate"/> grows it once the registry capacity is known.</param>
    /// <param name="writer">The mutation capability for the returned table. The caller must hand it to exactly one holder.</param>
    /// <returns>The table.</returns>
    internal static GateHoldTable Create(int capacity, out Writer writer)
    {
        var table = new GateHoldTable();
        table.Allocate(capacity);
        writer = new Writer(table);
        return table;
    }

    #region Sizing

    /// <summary>The number of slots the table holds state for.</summary>
    internal int Capacity => _held.Length;

    /// <summary>
    /// Grows the table to the registry's slot capacity. Capacity only grows; existing holds are kept.
    /// </summary>
    /// <param name="capacity">The sealed slot capacity.</param>
    internal void Allocate(int capacity)
    {
        if (capacity <= _held.Length)
            return;
        Array.Resize(ref _held, capacity);
    }

    #endregion

    #region Reads

    /// <summary>Whether the gate holds the slot's detail hidden.</summary>
    /// <param name="slot">A slot below <see cref="Capacity"/>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsHeld(int slot) => _held[slot];

    /// <summary>The number of held slots (regardless of the disabled-LOD setting).</summary>
    internal int HeldCount => _heldCount;

    #endregion

    /// <summary>
    /// The only mutation path of a <see cref="GateHoldTable"/>. There is one instance per table, handed out by
    /// <see cref="GateHoldTable.Create"/>; its holder is <see cref="GateHoldTracker"/>.
    /// </summary>
    internal sealed class Writer
    {
        private readonly GateHoldTable _table;

        /// <summary>
        /// Binds the writer to its table. A nested type's private constructor is not reachable from <see cref="GateHoldTable.Create"/>, so the
        /// one-writer rule is enforced here: the table issues exactly one writer, and <c>Create</c> (the only holder of a fresh table) takes it.
        /// </summary>
        /// <param name="table">The table this writer mutates; it must not have issued a writer yet.</param>
        /// <exception cref="InvalidOperationException">The table already issued its writer.</exception>
        internal Writer(GateHoldTable table)
        {
            if (table._writerIssued)
                throw new InvalidOperationException("The gate hold table's writer was already issued.");
            table._writerIssued = true;
            _table = table;
        }

        /// <summary>
        /// A slot reused by a different renderer starts unheld. The engine releases a held slot before it detaches the old entry, so this only clears a
        /// stale flag; the count belongs to <see cref="Release"/> and is left untouched.
        /// </summary>
        /// <param name="slot">The reused slot.</param>
        internal void ResetSlot(int slot) => _table._held[slot] = false;

        /// <summary>Marks the slot held and counts it. The caller checks <see cref="GateHoldTable.IsHeld"/> first.</summary>
        /// <param name="slot">The slot.</param>
        internal void Hold(int slot)
        {
            _table._held[slot] = true;
            _table._heldCount++;
        }

        /// <summary>Clears the slot's hold and uncounts it. The caller checks <see cref="GateHoldTable.IsHeld"/> first.</summary>
        /// <param name="slot">The slot.</param>
        internal void Release(int slot)
        {
            _table._held[slot] = false;
            _table._heldCount--;
        }
    }
}
