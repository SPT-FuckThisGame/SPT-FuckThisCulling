using System;
using System.Collections;
using System.Collections.Generic;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling
{
    internal sealed partial class PcGeometryGate
    {
        // Captured only with native static writers paused. A disabled LODGroup stops Unity's level selection;
        // renderer hides are independent: CanDisable PC details hide via enabled=false, all other renderers via forceRenderingOff.
        readonly Dictionary<LODGroup,bool> lodGroupOriginals=new Dictionary<LODGroup,bool>();
        readonly HashSet<LODGroup> writtenLodGroups=new HashSet<LODGroup>();
        int restoredLodGroups,relinquishedLodGroups,destroyedLodGroups;
        string LodGroupStatus=>$"; lodGroups owned {writtenLodGroups.Count}, restored {restoredLodGroups}, relinquished {relinquishedLodGroups}, destroyed {destroyedLodGroups}";
        // Shared walk over the native static-content list (null before PrepareStaticContent and after Dispose, which walks as empty): yields
        // each AutocullLODGroupCell. Census, ownership capture and desired-visibility capture share only this traversal and keep their own
        // filtering, counting and slicing. Allocation-free; a mutable struct, so never store it in a readonly field.
        internal struct StaticCellWalk
        {
            List<IAutocullAutomated>.Enumerator entries;
            bool open;
            AutocullLODGroupCell current;
            internal static StaticCellWalk Open()
            {
                var content=CullingGridContentSwitcher.list_0;
                return content==null?default:new StaticCellWalk{entries=content.GetEnumerator(),open=true};
            }
            public StaticCellWalk GetEnumerator()=>this;
            public AutocullLODGroupCell Current=>current;
            public bool MoveNext()
            {
                while(open&&entries.MoveNext())
                    if(entries.Current is AutocullLODGroupCell cell){current=cell;return true;}
                return false;
            }
        }
        // One-shot observation only: no ownership capture, native writes or persistent topology cache.
        internal static string CensusStaticCells(Dictionary<LODGroup,bool> visibility=null)
        {
            var content=CullingGridContentSwitcher.list_0;
            int cells=0,groups=0,disabled=0;
            foreach(var cell in StaticCellWalk.Open())
            {
                cells++;
                if(cell._lodGroups==null)continue;
                foreach(var group in cell._lodGroups)
                {
                    if(!SceneObject(group))continue;
                    groups++;if(!group.enabled)disabled++;
                    if(visibility!=null)
                        visibility[group]=!visibility.TryGetValue(group,out bool prior)?cell.IsAutocullVisible:prior&&cell.IsAutocullVisible;
                }
            }
            return "cells:"+cells+",lod_groups:"+groups+",lod_groups_disabled:"+disabled+",list_state:"+(content==null?"null":content.Count==0?"empty":"populated");
        }

        IEnumerator CaptureLodGroupsSteps()
        {
            if(lodGroupOriginals.Count==0)
                restoredLodGroups=relinquishedLodGroups=destroyedLodGroups=0;
            foreach(var cell in StaticCellWalk.Open())
            {
                if(cell._lodGroups!=null)
                    foreach(var group in cell._lodGroups)
                    {
                        if(SceneObject(group)&&!lodGroupOriginals.ContainsKey(group))
                            lodGroupOriginals.Add(group,group.enabled);
                        yield return null;
                    }
                yield return null;
            }
        }

        IEnumerator EnableLodGroupsSteps()
        {
            foreach(var pair in lodGroupOriginals)
            {
                var group=pair.Key;
                // Do not steal an original enable or reassert after an external disable.
                if(group!=null&&!pair.Value&&!writtenLodGroups.Contains(group)&&!group.enabled)
                {
                    writtenLodGroups.Add(group); // Journal before writing, including failed setters.
                    group.enabled=true;
                }
                yield return null;
            }
        }

        int RestoreLodGroups()
        {
            int failures=0;
            foreach(var group in writtenLodGroups)
            {
                if(group==null){destroyedLodGroups++;continue;}
                try
                {
                    if(!group.enabled){relinquishedLodGroups++;continue;}
                    // Only originally disabled groups are written. Restore exactly: the
                    // native queue compares its cached cell bool and may never rewrite it.
                    group.enabled=lodGroupOriginals[group];
                    restoredLodGroups++;
                }
                catch(Exception){failures++;}
            }
            writtenLodGroups.Clear();
            lodGroupOriginals.Clear();
            return failures;
        }
    }
}
