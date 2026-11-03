using System;
using System.Collections;
using System.Collections.Generic;
using FuckThisCulling.Diagnostics;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Journal of the LODGroups of Perfect Culling's static cells that the gate re-enables at the D handoff: captures each group's original
/// <c>enabled</c>, writes only groups that were originally disabled and still are, and restores exactly those on every exit.
/// </summary>
/// <remarks>
/// Main-thread only. The captured set is also what the engine's <c>DisabledLods</c> feature consults (through the gate) to never touch groups the
/// PC static cells own, so the capture must exist before the engine decides about a group.
/// </remarks>
internal sealed class PcLodGroupOwnership
{
    // Captured only with native static writers paused. A disabled LODGroup stops Unity's level selection;
    // renderer hides are independent: CanDisable PC details hide via enabled=false, all other renderers via forceRenderingOff.
    private readonly Dictionary<LODGroup, bool> _lodGroupOriginals = [];
    private readonly HashSet<LODGroup> _writtenLodGroups = [];
    private int _restoredLodGroups;
    private int _relinquishedLodGroups;
    private int _destroyedLodGroups;

    #region Ownership state

    /// <summary>Counts of owned, restored, relinquished and destroyed groups, as a status suffix beginning with <c>"; "</c>.</summary>
    internal string LodGroupStatus => $"; lodGroups owned {_writtenLodGroups.Count}, restored {_restoredLodGroups}, " +
        $"relinquished {_relinquishedLodGroups}, destroyed {_destroyedLodGroups}";
    /// <summary>Whether the group belongs to a PC static cell captured by <see cref="CaptureLodGroupsSteps"/>.</summary>
    /// <param name="group">The LODGroup.</param>
    internal bool IsCaptured(LODGroup group) => _lodGroupOriginals.ContainsKey(group);

    #endregion

    #region Static cell inventory

    /// <summary>
    /// Shared walk over the native static-content list (null before <c>PrepareStaticContent</c> and after Dispose, which walks as empty): yields
    /// each <c>AutocullLODGroupCell</c>. Census, ownership capture and desired-visibility capture share only this traversal and keep their own
    /// filtering, counting and slicing. Allocation-free; a mutable struct, so never store it in a readonly field.
    /// </summary>
    internal struct StaticCellWalk
    {
        private List<IAutocullAutomated>.Enumerator _entries;
        private bool _open;
        private AutocullLODGroupCell _current;
        /// <summary>Starts a walk over the native static-content list; the walk is empty when the list is null.</summary>
        /// <returns>The walk, usable directly in <c>foreach</c>.</returns>
        internal static StaticCellWalk Open()
        {
            var content = CullingGridContentSwitcher.list_0;
            return content == null ? default : new StaticCellWalk { _entries = content.GetEnumerator(), _open = true };
        }
        /// <summary>Returns the walk itself so <c>foreach</c> allocates nothing.</summary>
        public readonly StaticCellWalk GetEnumerator() => this;
        /// <summary>The cell the last successful <see cref="MoveNext"/> reached.</summary>
        public readonly AutocullLODGroupCell Current => _current;
        /// <summary>Advances to the next <c>AutocullLODGroupCell</c> entry, skipping entries of other kinds.</summary>
        /// <returns>False when the list is exhausted.</returns>
        public bool MoveNext()
        {
            while (_open && _entries.MoveNext())
            {
                if (_entries.Current is AutocullLODGroupCell cell)
                {
                    _current = cell;
                    return true;
                }
            }

            return false;
        }
    }
    /// <summary>
    /// One-shot observation of the static cells: no ownership capture, native writes or persistent topology cache.
    /// </summary>
    /// <param name="visibility">When given, receives each scene LODGroup's cell visibility, combined with AND across the cells that list it.</param>
    /// <returns>A diagnostic string with the cell, LODGroup and disabled-LODGroup counts and the state of the native list.</returns>
    internal static string CensusStaticCells(Dictionary<LODGroup, bool> visibility = null)
    {
        var content = CullingGridContentSwitcher.list_0;
        int cells = 0;
        int groups = 0;
        int disabled = 0;
        foreach (var cell in StaticCellWalk.Open())
        {
            cells++;
            if (cell._lodGroups == null)
                continue;
            foreach (var group in cell._lodGroups)
            {
                if (!PcGeometryGate.SceneObject(group))
                    continue;
                groups++;
                if (!group.enabled)
                    disabled++;
                if (visibility != null)
                    visibility[group] = !visibility.TryGetValue(group, out bool prior) ? cell.IsAutocullVisible : prior && cell.IsAutocullVisible;
            }
        }
        return "cells:" + cells + ",lod_groups:" + groups + ",lod_groups_disabled:" + disabled +
            ",list_state:" + (content == null ? "null" : content.Count == 0 ? "empty" : "populated");
    }

    #endregion

    #region Capture, enable and restore

    /// <summary>
    /// Captures the original <c>enabled</c> of every scene LODGroup in the static cells, once per group, yielding between bounded steps. Resets the
    /// status counters when nothing was held. Runs in the handoff snapshot phase, before any write.
    /// </summary>
    internal IEnumerator CaptureLodGroupsSteps()
    {
        if (_lodGroupOriginals.Count == 0)
            _restoredLodGroups = _relinquishedLodGroups = _destroyedLodGroups = 0;
        foreach (var cell in StaticCellWalk.Open())
        {
            if (cell._lodGroups != null)
            {
                foreach (var group in cell._lodGroups)
                {
                    if (PcGeometryGate.SceneObject(group) && !_lodGroupOriginals.ContainsKey(group))
                        _lodGroupOriginals.Add(group, group.enabled);
                    yield return null;
                }
            }

            yield return null;
        }
    }

    /// <summary>
    /// Re-enables every captured group that was originally disabled and is still disabled, yielding between steps. Never steals an original enable
    /// or reasserts after an external disable. The group is journaled before the write, including failed setters, so restore revisits it.
    /// </summary>
    internal IEnumerator EnableLodGroupsSteps()
    {
        foreach (var pair in _lodGroupOriginals)
        {
            var group = pair.Key;
            // Do not steal an original enable or reassert after an external disable.
            if (group != null && !pair.Value && !_writtenLodGroups.Contains(group) && !group.enabled)
            {
                _writtenLodGroups.Add(group); // Journal before writing, including failed setters.
                group.enabled = true;
                NativeWriteTrace.Record(group, NativeWriteTrace.LodGroupEnabled, 1);
            }
            yield return null;
        }
    }

    /// <summary>
    /// Restores exactly the original <c>enabled</c> of every group this journal wrote, then clears the journal. A group that is already disabled is
    /// relinquished (another owner changed it) and a destroyed group is only counted.
    /// </summary>
    /// <returns>The number of groups whose restore threw.</returns>
    internal int RestoreLodGroups()
    {
        int failures = 0;
        foreach (var group in _writtenLodGroups)
        {
            if (group == null)
            {
                _destroyedLodGroups++;
                continue;
            }
            try
            {
                if (!group.enabled)
                {
                    _relinquishedLodGroups++;
                    continue;
                }
                // Only originally disabled groups are written. Restore exactly: the
                // native queue compares its cached cell bool and may never rewrite it.
                bool originalEnabled = _lodGroupOriginals[group];
                group.enabled = originalEnabled;
                NativeWriteTrace.Record(group, NativeWriteTrace.LodGroupEnabled, originalEnabled ? 1 : 0);
                _restoredLodGroups++;
            }
            catch (Exception)
            {
                failures++;
            }
        }
        _writtenLodGroups.Clear();
        _lodGroupOriginals.Clear();
        return failures;
    }

    #endregion
}
