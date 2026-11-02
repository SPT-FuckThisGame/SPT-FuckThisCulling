using System;
using System.Collections;
using System.Collections.Generic;
using FuckThisCulling.Diagnostics;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

internal sealed class PcLodGroupOwnership
{
    // Captured only with native static writers paused. A disabled LODGroup stops Unity's level selection;
    // renderer hides are independent: CanDisable PC details hide via enabled=false, all other renderers via forceRenderingOff.
    private readonly Dictionary<LODGroup, bool> _lodGroupOriginals = new Dictionary<LODGroup, bool>();
    private readonly HashSet<LODGroup> _writtenLodGroups = new HashSet<LODGroup>();
    private int _restoredLodGroups;
    private int _relinquishedLodGroups;
    private int _destroyedLodGroups;
    internal string LodGroupStatus => $"; lodGroups owned {_writtenLodGroups.Count}, restored {_restoredLodGroups}, " +
        $"relinquished {_relinquishedLodGroups}, destroyed {_destroyedLodGroups}";
    internal bool IsCaptured(LODGroup group) => _lodGroupOriginals.ContainsKey(group);
    // Shared walk over the native static-content list (null before PrepareStaticContent and after Dispose, which walks as empty): yields
    // each AutocullLODGroupCell. Census, ownership capture and desired-visibility capture share only this traversal and keep their own
    // filtering, counting and slicing. Allocation-free; a mutable struct, so never store it in a readonly field.
    internal struct StaticCellWalk
    {
        private List<IAutocullAutomated>.Enumerator _entries;
        private bool _open;
        private AutocullLODGroupCell _current;
        internal static StaticCellWalk Open()
        {
            var content = CullingGridContentSwitcher.list_0;
            return content == null ? default : new StaticCellWalk { _entries = content.GetEnumerator(), _open = true };
        }
        public StaticCellWalk GetEnumerator() => this;
        public AutocullLODGroupCell Current => _current;
        public bool MoveNext()
        {
            while (_open && _entries.MoveNext())
                if (_entries.Current is AutocullLODGroupCell cell)
                {
                    _current = cell;
                    return true;
                }
            return false;
        }
    }
    // One-shot observation only: no ownership capture, native writes or persistent topology cache.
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

    internal IEnumerator CaptureLodGroupsSteps()
    {
        if (_lodGroupOriginals.Count == 0)
            _restoredLodGroups = _relinquishedLodGroups = _destroyedLodGroups = 0;
        foreach (var cell in StaticCellWalk.Open())
        {
            if (cell._lodGroups != null)
                foreach (var group in cell._lodGroups)
                {
                    if (PcGeometryGate.SceneObject(group) && !_lodGroupOriginals.ContainsKey(group))
                        _lodGroupOriginals.Add(group, group.enabled);
                    yield return null;
                }
            yield return null;
        }
    }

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
}
