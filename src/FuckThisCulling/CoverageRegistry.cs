using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        sealed partial class Entry
        {
            internal bool dynamic,retired,boundsDirty,attachedToPlayer;
            internal MeshFilter filter;internal Mesh mesh;internal Bounds rawBounds;internal Transform parent;
            internal LootItem loot;internal WorldInteractiveObject interactive;internal WindowBreaker window;
            internal Rigidbody body;internal Animator animator;internal Animation animation;
            internal Transform anchor,anchorParent;
            internal int dynamicIndex,auditIndex=-1,rendererId,incarnation,checkedPass=-1,checkedVersion;internal byte lastState=255,coldAuditRemaining;
            internal Transform transform;internal GameObject gameObject;
            internal bool preparedMetadata,decal;
        }
        readonly Dictionary<MeshRenderer,int> rendererIndex=new Dictionary<MeshRenderer,int>();
        readonly Dictionary<Component,List<int>> ownerEntries=new Dictionary<Component,List<int>>();
        readonly HashSet<MeshRenderer> scanSeen=new HashSet<MeshRenderer>();
        readonly List<int> dynamicEntries=new List<int>(),dirtyBounds=new List<int>(),freeDynamicEntries=new List<int>();
        List<int> coverageAuditEntries=new List<int>();
        readonly Queue<Component> ownerQueue=new Queue<Component>();readonly HashSet<Component> queuedOwners=new HashSet<Component>(),retiredOwners=new HashSet<Component>();
        readonly Dictionary<Component,float> activationDeadline=new Dictionary<Component,float>();
        static readonly List<int> EmptyOwnerIndices=new List<int>(0);
        List<int> ownerIndexBuffer;
        List<MeshRenderer> ownerRendererBuffer;
        internal int OwnerLookupScans;
        CoverageLifecycle coverageLifecycle;
        bool registryReady,nativeGlassActive,coverageAuditScope;int coverageFrame=-1,coveragePass,refreshCursor,unownedRefreshes,ownerInspections,registrationSerial;
        bool smallDistanceEnabled;float smallDiameter,smallDistance;
        bool boxSettingsCaptured;float boxScale,boxPadding,staticBoxPadding=-1;
        float depthBiasMaxMetres;
        int detailMode;float detailDistance,detailDiameter,detailVisibleArea;
        Vector2 detailOutputSize;
        internal double CoverageMs;
        double coverageAuditMs;
        internal int CoverageAuditChecks,CoverageAuditCheapChecks,CoverageAuditBoundsReads;
        internal long CoverageInvalidations,CoverageRestorations,DynamicCapacityDrops;
        internal int DynamicCount=>dynamicEntries.Count;
        internal int AuditedDynamicCount=>coverageAuditEntries?.Count??0;
        internal bool NativeGlassActive=>nativeGlassActive;
        internal int ActiveDetailPolicy=>detailMode;
        internal Vector2 DetailDisplayPixels=>detailOutputSize;
        void AddCandidate(MeshRenderer renderer,MeshFilter filter,Material[] materials)
        {
            if(scanSeen.Contains(renderer))return;
            AddPreparedCandidate(CandidateMetadata(renderer,filter,materials,AncestorContext.Above(renderer.transform)));
        }
        void AddPreparedCandidate(Entry e)
        {
            var renderer=e.renderer;
            if(!scanSeen.Add(renderer))return;
            if(!e.preparedMetadata){CaptureBounds(e);e.parent=e.transform.parent;e.mesh=e.filter.sharedMesh;}
            e.pc=pc.Owned.Contains(renderer);e.proxy=pc.Proxies.Contains(renderer);e.incarnation=++registrationSerial;
            if(registryReady)e.dynamic=true; // Every late/reused slot needs incarnation validation.
            if(e.dynamic&&!preparing&&host.Mode!=TestMode.D)return;
            if(!e.preparedMetadata)SetAnchor(e);
            if(!registryReady){entries.Add(e);return;}
            int index;
            if(freeDynamicEntries.Count>0)
            {
                int last=freeDynamicEntries.Count-1;index=freeDynamicEntries[last];freeDynamicEntries.RemoveAt(last);
                DetachDisabledLod(index,entries[index]);
                e.version=entries[index].version+1;e.boundsDirty=entries[index].boundsDirty;entries[index]=e;
            }
            else
            {
                if(entries.Count>=boxes.Length){scanSeen.Remove(renderer);DynamicCapacityDrops++;return;}
                index=entries.Count;entries.Add(e);
            }
            SyncHeldBit(index);
            CaptureBounds(e);rendererIndex.Add(renderer,index);BindOwners(index);
            if(preparing)
            {
                // Late preparation/handoff additions already contributed their initial
                // box count; reconciliation must replace, not double-count, that box.
                e.handoffSeeded=true;MarkHandoffDirty(index);
                if(pc.IsOff)pc.CaptureRendererBaseline(renderer);
            }
            Metrics?.Add(RuntimeMetrics.Counter.BoundsReads);
            AttachShadowGroups(e);
            // A gate hide that happened before this entry existed (startup retention, proxies, rebuilt engine) is counted now.
            if(pc.HidesDetail(renderer))PcDetailHidden(renderer);
            if(e.dynamic){e.dynamicIndex=dynamicEntries.Count;dynamicEntries.Add(index);}
            boxes[index]=MakeBox(e,e.rawBounds);if(boxes[index].valid==1){Eligible[e.kind]++;eligibleLayerMask|=1<<renderer.gameObject.layer;}
            if(e.dynamic)SyncCoverageAudit(index);
            InvalidateCoveragePackets(index);deltaCache.Invalidate(index);MarkBoundsDirty(index);
        }
        void InitializeCoverage()
        {
            var work=InitializeCoverageSteps(false);while(work.MoveNext()) { }
        }
        System.Collections.IEnumerator InitializeCoverageSteps(bool prepared)
        {
            boxScale=host.BoundsScale.Value;boxPadding=host.BoundsPadding.Value;staticBoxPadding=host.StaticBoundsPadding?.Value??-1;boxSettingsCaptured=true;
            orientedBounds=host.OrientedBounds?.Value??false;
            depthBiasMaxMetres=host.DepthBiasMaxMetres?.Value??0f;
            detailMode=(preparing||host.Mode==TestMode.D)?Math.Min(2,Math.Max(0,(int)(host.DetailPolicy?.Value??DistantDetailPolicy.Conservative))):0;
            detailDistance=host.DetailDistance?.Value??100f;detailDiameter=host.DetailDiameter?.Value??2f;detailVisibleArea=host.DetailVisibleArea?.Value??4f;
            heldGlimpseArea=host.HeldGlimpseArea?.Value??8f;
            detailOutputSize=DetailDisplaySize();
            if(detailOutputSize.x<=0||detailOutputSize.y<=0)detailMode=0;
            smallDistanceEnabled=host.SmallObjectDistanceCull.Value;smallDiameter=host.SmallObjectDiameter.Value;smallDistance=host.SmallObjectDistance.Value;
            nativeGlassActive=WindowsManager.Instance!=null&&WindowsManager.Instance.isActiveAndEnabled;
            if(!prepared&&(preparing||host.Mode==TestMode.D)&&host.CullLoot.Value)
                foreach(var loot in Resources.FindObjectsOfTypeAll<LootItem>())
                    if(PcGeometryGate.SceneObject(loot)&&loot.gameObject.activeInHierarchy&&loot.GetComponentInParent<EFT.Player>(true)==null)Walk(loot.transform,false);
            // Match the original static-before-dynamic ordering without sorting,
            // allocating a second registry or making an unbudgeted bulk copy.
            int left=0,right=entries.Count-1;
            while(left<right)
            {
                if(!entries[left].dynamic)left++;
                else if(entries[right].dynamic)right--;
                else {var swap=entries[left];entries[left++]=entries[right];entries[right--]=swap;}
                yield return null;
            }
            for(int i=0;i<entries.Count;i++)
            {
                var e=entries[i];rendererIndex.Add(e.renderer,i);
                if(e.dynamic){e.dynamicIndex=dynamicEntries.Count;dynamicEntries.Add(i);BindOwners(i);SyncCoverageAudit(i);}
                yield return null;
            }
            registryReady=true;
            if(!preparing&&host.Mode==TestMode.D)coverageLifecycle=new CoverageLifecycle(BeforeOwnerMutation,AfterOwnerMutation,Fail);
        }
        IEnumerable<Component> Owners(Entry e)
        {
            if(e.loot!=null)yield return e.loot;if(e.interactive!=null)yield return e.interactive;if(e.window!=null)yield return e.window;
            if(e.body!=null)yield return e.body;if(e.animator!=null)yield return e.animator;if(e.animation!=null)yield return e.animation;
        }
        void BindOwners(int index)
        {
            foreach(var owner in Owners(entries[index]))
            {if(!ownerEntries.TryGetValue(owner,out var indices))ownerEntries.Add(owner,indices=new List<int>());indices.Add(index);}
        }
        static void SetAnchor(Entry e)
        {
            Component owner=(Component)e.loot??(Component)e.interactive??(Component)e.window??(Component)e.body??(Component)e.animator??e.animation;
            e.anchor=owner!=null?owner.transform:e.transform;e.anchorParent=e.anchor.parent;
        }
        void RebindOwners(int index)
        {
            var e=entries[index];e.coldAuditRemaining=0;
            DetachDisabledLod(index,e);
            foreach(var owner in Owners(e).ToArray())if(ownerEntries.TryGetValue(owner,out var list)){list.Remove(index);if(list.Count==0)ownerEntries.Remove(owner);}
            var r=e.renderer;ReadOwners(e);
            e.unsupportedRecoveryDriver=HasUnsupportedDriver(e);
            e.kind=MaterialKind(r.sharedMaterials,out e.decal);if(e.window!=null)e.kind=2;
            BindOwners(index);SetAnchor(e);SyncCoverageAudit(index);
        }
        void SyncCoverageAudit(int index)
        {
            if(coverageAuditEntries==null)coverageAuditEntries=new List<int>(); // Isolated CPU fixtures.
            var e=entries[index];
            bool audit=e.dynamic&&!e.retired&&e.loot==null&&e.interactive==null&&e.window==null;
            if(audit&&e.auditIndex<0){e.auditIndex=coverageAuditEntries.Count;coverageAuditEntries.Add(index);SyncAuditLane(index);auditStudy?.Added(index);}
            else if(!audit)RemoveCoverageAudit(index);
            else SyncAuditLane(index);
        }
        void RemoveCoverageAudit(int index)
        {
            var e=entries[index];e.coldAuditRemaining=0;if(e.auditIndex<0)return;
            auditStudy?.Removed(e);
            int tail=coverageAuditEntries[coverageAuditEntries.Count-1];coverageAuditEntries[e.auditIndex]=tail;entries[tail].auditIndex=e.auditIndex;
            coverageAuditEntries.RemoveAt(coverageAuditEntries.Count-1);e.auditIndex=-1;SyncAuditLane(index);
        }
        List<int> OwnerIndices(Component owner)=>GatherOwnerIndices(owner,false);
        List<int> GatherOwnerIndices(Component owner,bool descendants)
        {
            if(owner==null)return EmptyOwnerIndices;
            bool bound=ownerEntries.TryGetValue(owner,out var membership);
            bool blocked=CoverageLifecycle.PlayerOwner(owner)||owner is LootItem&&!owner.gameObject.activeInHierarchy;
            if(blocked&&!bound)return EmptyOwnerIndices;
            // Callers finish consuming this snapshot before another lookup. RetireEntry
            // mutates ownerEntries, so returning its binding list directly is unsafe.
            var indices=ownerIndexBuffer??(ownerIndexBuffer=new List<int>());
            indices.Clear();
            if(bound)indices.AddRange(membership);
            if(blocked||bound&&!descendants)return indices;
            // A native Init can adopt renderers already tracked under a different
            // owner. Use Unity's list overload; warmed hook paths allocate no arrays.
            var renderers=ownerRendererBuffer??(ownerRendererBuffer=new List<MeshRenderer>());
            renderers.Clear();OwnerLookupScans++;
            owner.GetComponentsInChildren<MeshRenderer>(true,renderers);
            foreach(var renderer in renderers)
                if(rendererIndex.TryGetValue(renderer,out int index)&&!indices.Contains(index))indices.Add(index);
            renderers.Clear();return indices;
        }
        static bool HasUnsupportedDriver(Entry e)=>e.loot==null&&e.interactive==null&&e.window==null&&(e.body!=null||e.animator!=null||e.animation!=null);
        bool CoverageEligible(Entry e)=>CoverageReason(e,true)==AuditReason.Eligible;
        AuditReason CoverageReason(Entry e,bool count)
        {
            var metrics=count?Metrics:null;
            if(e.attachedToPlayer){metrics?.Add(RuntimeMetrics.Counter.CoveragePlayer);return AuditReason.Player;}
            // Unknown drivers retain the original native short-circuit query order.
            if(e.loot==null&&e.interactive==null&&e.window==null&&
                (e.body!=null||e.animator!=null||e.animation!=null)){metrics?.Add(RuntimeMetrics.Counter.CoverageUnknownDriver);return AuditReason.UnknownDriver;}
            if(e.kind==2&&nativeGlassActive){metrics?.Add(RuntimeMetrics.Counter.CoverageNativeGlass);return AuditReason.NativeGlass;}
            // WindowBreaker mutates only its own Renderer and spawns pieces after damage; sibling panes under
            // the same intact owner are untouched and restore with the owner before any break.
            if(e.window!=null&&(!host.CullWindows.Value||e.window.IsDamaged||e.window.BrakeByDefault)){metrics?.Add(RuntimeMetrics.Counter.CoverageWindow);return AuditReason.Window;}
            if(e.loot!=null&&(!host.CullLoot.Value||e.loot.IsPhysicsOn||e.loot.RigidBody!=null||e.loot.Platform!=null||e.loot is EFT.Interactive.Corpse)){metrics?.Add(RuntimeMetrics.Counter.CoverageLoot);return AuditReason.Loot;}
            if(e.dynamic&&e.loot==null&&e.window==null&&!host.CullMovables.Value){metrics?.Add(RuntimeMetrics.Counter.CoverageMovable);return AuditReason.Movable;}
            return AuditReason.Eligible;
        }
        Box MakeBox(Entry e,Bounds b)
        {
            uint tag=e.kind;
            if(e.decal)tag|=1024u;
            if(smallDistanceEnabled&&b.extents.magnitude*2<=smallDiameter)tag|=256;
            // An owned entry stays a candidate whatever its flags: our own hide may be enabled=false.
            bool visibleCandidate=EligibleNow(e)&&(!e.dynamic||e.startupCandidate||e.owned||pc?.HasRetainedHidden(e.renderer)==true||e.renderer.enabled&&!e.renderer.forceRenderingOff);
            float staticPadding=boxSettingsCaptured?staticBoxPadding:host.StaticBoundsPadding?.Value??-1;
            bool useStaticPadding=staticPadding>=0&&!e.dynamic&&(e.kind==0||e.kind==2);
            if(useStaticPadding)tag|=512;
            float scale=boxSettingsCaptured?boxScale:host.BoundsScale.Value;
            float padding=useStaticPadding?staticPadding:boxSettingsCaptured?boxPadding:host.BoundsPadding.Value;
            e.orientedBox=TryOrientedAxes(e.localBounds,e.matrix,b,scale,padding,orientedBounds,e.staticBatched,out e.axes);
            return new Box{center=b.center,extent=b.extents*scale+Vector3.one*padding,tag=tag,valid=visibleCandidate?1u:0u};
        }
        void MarkBoundsDirty(int index)
        {
            if(boxAxes!=null)boxAxes[index]=entries[index].axes;
            ConfigureClassification(index);
            // All runtime validity transitions (including cold recovery) pass here.
            // Adopt retained PC flags before either owner can write another hide.
            if(!preparing)SeedStartupVisibility(index);
            auditStudy?.Query(entries[index],boxes[index].valid);
            SyncAuditLane(index);
            var e=entries[index];if(e.boundsDirty)return;e.boundsDirty=true;dirtyBounds.Add(index);
        }
        void FlushBounds()
        {
            if(dirtyBounds.Count==0)return;
            Metrics?.Add(RuntimeMetrics.Counter.DirtyBoundsEntries,dirtyBounds.Count);
            dirtyBounds.Sort();int first=dirtyBounds[0],last=first;
            for(int i=1;i<dirtyBounds.Count;i++)
            {
                int next=dirtyBounds[i];
                if(next-last<=16){last=next;continue;}
                bounds.SetData(boxes,first,first,last-first+1);axesBounds?.SetData(boxAxes,first,first,last-first+1);Metrics?.Add(RuntimeMetrics.Counter.BoundsUploadRanges);Metrics?.Add(RuntimeMetrics.Counter.BoundsUploadElements,last-first+1);first=last=next;
            }
            bounds.SetData(boxes,first,first,last-first+1);
            axesBounds?.SetData(boxAxes,first,first,last-first+1);
            Metrics?.Add(RuntimeMetrics.Counter.BoundsUploadRanges);Metrics?.Add(RuntimeMetrics.Counter.BoundsUploadElements,last-first+1);
            foreach(int index in dirtyBounds)entries[index].boundsDirty=false;dirtyBounds.Clear();
        }
        void InvalidateEntry(int index)
        {
            WakeColdRecovery(index);
            var e=entries[index];bool wasOwned=e.owned;Restore(index);if(wasOwned)CoverageRestorations++;BehindDequeue(index);CancelHide(index);RemoveDesired(index);RemoveWaiting(index);RemoveRetry(index);
            auditStudy?.Change(e,0);
            e.lastState=255;e.coldAuditRemaining=0;
            e.admitted=false;e.occludedSamples=0;e.version++;InvalidateCoveragePackets(index);deltaCache.Invalidate(index);CoverageInvalidations++;
            CopyFrustumCounts();
        }
        void PromoteDynamic(int index)
        {
            var e=entries[index];if(e.dynamic)return;
            pc?.ReleaseRetainedForMutation(e.renderer);
            InvalidateEntry(index);e.dynamic=true;e.dynamicIndex=dynamicEntries.Count;dynamicEntries.Add(index);
            SyncPcFollow(index);SyncBehind(index);
            SyncCoverageAudit(index);
            if((boxes[index].tag&512u)!=0)
            {
                // A promoted static mesh must use the dynamic proof volume,
                // not retain a static-only padding override.
                uint valid=boxes[index].valid;
                boxes[index]=MakeBox(e,e.rawBounds);boxes[index].valid=valid;MarkBoundsDirty(index);
            }
        }
        void RetireEntry(int index)
        {
            var e=entries[index];if(e.retired)return;
            pc?.ReleaseRetainedForMutation(e.renderer);
            InvalidateEntry(index);if(boxes[index].valid==1)Eligible[e.kind]--;
            DetachDisabledLod(index,e);
            DetachShadowGroups(e);
            boxes[index].valid=20;MarkBoundsDirty(index);e.retired=true;
            auditStudy?.Change(e,4);
            RemoveCoverageAudit(index);
            if(!ReferenceEquals(e.renderer,null)){rendererIndex.Remove(e.renderer);scanSeen.Remove(e.renderer);}
            foreach(var owner in Owners(e).ToArray())
                if(ownerEntries.TryGetValue(owner,out var indices)){indices.Remove(index);if(indices.Count==0)ownerEntries.Remove(owner);}
            if(e.dynamic)
            {
                int tail=dynamicEntries[dynamicEntries.Count-1];dynamicEntries[e.dynamicIndex]=tail;entries[tail].dynamicIndex=e.dynamicIndex;dynamicEntries.RemoveAt(dynamicEntries.Count-1);
                freeDynamicEntries.Add(index);
            }
        }
        void BeforeOwnerMutation(Component owner,bool retire)
        {
            if(disposed||ReferenceEquals(owner,null))return;
            if(CoverageLifecycle.PlayerOwner(owner))
            {
                // Held equipment that was never world loot has no membership. In
                // particular, do not add every bot weapon/ammo owner to retiredOwners.
                if(ownerEntries.TryGetValue(owner,out var held))
                    while(held.Count>0)RetireEntry(held[held.Count-1]);
                activationDeadline.Remove(owner);return;
            }
            pc?.ReleaseRetainedOwner(owner);
            if(retire)retiredOwners.Add(owner);
            if(retire)activationDeadline.Remove(owner);
            var indices=OwnerIndices(owner);
            // Retiring modifies the binding list. Mutations retain the existing
            // incarnation but immediately revoke every queued/applied proof.
            if(retire){foreach(int index in indices)RetireEntry(index);}
            else foreach(int index in indices)InvalidateEntry(index);
        }
        void AfterOwnerMutation(Component owner,bool initialized)
        {
            if(disposed||owner==null)return;
            if(CoverageLifecycle.PlayerOwner(owner)){BeforeOwnerMutation(owner,true);return;}
            if(initialized)retiredOwners.Remove(owner);
            if(retiredOwners.Contains(owner))return;
            if(initialized||!owner.gameObject.activeInHierarchy)activationDeadline[owner]=Time.unscaledTime+5;
            if(!queuedOwners.Add(owner))return;
            ownerQueue.Enqueue(owner);
        }
        void InspectOwner(Component owner)
        {
            if(owner==null||retiredOwners.Contains(owner)||!PcGeometryGate.SceneObject(owner))return;
            if(CoverageLifecycle.PlayerOwner(owner)){BeforeOwnerMutation(owner,true);return;}
            // Inactive pooled equipment cannot contribute candidates. Its bound
            // membership still retires, without descendant discovery.
            var indices=GatherOwnerIndices(owner,true);
            foreach(int index in indices)RetireEntry(index);
            if(!owner.gameObject.activeInHierarchy)return;
            if(owner is WindowBreaker window&&(window.IsDamaged||window.BrakeByDefault))return;
            Walk(owner.transform,false);
        }
        void RefreshCoverage()
        {RefreshCoverageCore(false);}
        void RefreshOwnedCoverage()
        {
            // Settled objects keep their cached world-space proof. Known native
            // mutations revoke it synchronously through CoverageLifecycle. Do
            // not re-walk every held object before each camera render.
        }
        void RefreshCoverageCore(bool ownedOnly)
        {
            if(dynamicEntries==null){Metrics?.Add(RuntimeMetrics.Counter.CoverageNoRegistry);return;} // Isolated uninitialized CPU fixtures.
            AttachAuditPopulation(Metrics);auditStudy?.Batch();
            coverageLifecycle?.ReportMutations(host);
            long start=Stopwatch.GetTimestamp();
            if(coverageFrame!=Time.frameCount){coverageFrame=Time.frameCount;CoverageMs=coverageAuditMs=0;CoverageAuditChecks=CoverageAuditCheapChecks=CoverageAuditBoundsReads=0;unownedRefreshes=ownerInspections=coldRecoveryFrameVisits=0;}
            coveragePass++;
            try
            {
                bool manager=WindowsManager.Instance!=null&&WindowsManager.Instance.isActiveAndEnabled;
                if(manager!=nativeGlassActive)
                {
                    nativeGlassActive=manager;
                    // Ownership transitions are rare; invalidate every pane,
                    // including static panes, before the native path can take over.
                    for(int i=0;i<entries.Count;i++)if(!entries[i].retired&&entries[i].kind==2)
                    {pc?.ReleaseRetainedForMutation(entries[i].renderer);InvalidateEntry(i);uint valid=EligibleNow(entries[i])?1u:0u;if(boxes[i].valid==1)Eligible[2]--;boxes[i].valid=valid;if(valid==1)Eligible[2]++;MarkBoundsDirty(i);}
                }
                if(!Frozen)
                    for(int n=0,limit=Math.Min(Math.Max(0,4-ownerInspections),ownerQueue.Count);n<limit;n++)
                    {
                        ownerInspections++;
                        Metrics?.Add(RuntimeMetrics.Counter.OwnerInspections);
                        var owner=ownerQueue.Dequeue();queuedOwners.Remove(owner);
                        if(owner!=null&&!retiredOwners.Contains(owner)&&!owner.gameObject.activeInHierarchy&&activationDeadline.TryGetValue(owner,out float deadline)&&Time.unscaledTime<deadline)
                        {Metrics?.Add(RuntimeMetrics.Counter.OwnerDeferred);queuedOwners.Add(owner);ownerQueue.Enqueue(owner);continue;}
                        if(!ReferenceEquals(owner,null))activationDeadline.Remove(owner);
                        InspectOwner(owner);
                    }
                // Hook-covered loot/doors/windows never enter this audit list:
                // they retain cached bounds until a native lifecycle mutation.
                // Only unrecognized entries have a bounded fallback audit.
                // A queued hide still checks its actual geometry before writing.
                if(!ownedOnly)
                {
                    if(!auditLanesReady)InitializeAuditLanes();
                    RunBackgroundAudit(ColdRecoveryCount>0||coldRecovery.Phase!=FuckThisCulling.ColdRecoveryPhase.Idle?Time.unscaledTimeAsDouble:0);
                }
            }
            catch(Exception ex){Fail(ex);}
            finally{double elapsed=MillisecondsSince(start);CoverageMs+=elapsed;Metrics?.Duration(RuntimeMetrics.Counter.CoverageMs,elapsed);Metrics?.Add(RuntimeMetrics.Counter.CoverageCalls);}
        }
        void RefreshDynamicEntry(int index)
        {
            bool audit=coverageAuditScope;coverageAuditScope=false;
            try{RefreshDynamicEntryCore(index);}
            finally{coverageAuditScope=audit;}
        }
        bool RefreshDynamicEntryCore(int index)
        {
            var e=entries[index];bool fullRefresh=false;
            try
            {
            if(e.retired){e.coldAuditRemaining=0;Metrics?.Add(RuntimeMetrics.Counter.AuditRetired);return false;}
            if(e.coldAuditRemaining!=0&&(!coverageAuditScope||!e.dynamic||e.attachedToPlayer||boxes[index].valid!=0||e.owned||e.pending||e.desired||e.waiting||e.retry||e.admitted))e.coldAuditRemaining=0;
            if(e.checkedPass==coveragePass&&e.checkedVersion==e.version){Metrics?.Add(RuntimeMetrics.Counter.AuditAlreadyChecked);return false;}
            var r=e.renderer;if(r==null){Metrics?.Add(RuntimeMetrics.Counter.AuditMissingRenderer);RetireEntry(index);return false;}
            bool playerChecked=e.owned||e.attachedToPlayer;
            if(playerChecked&&RejectPlayerAncestry(index)){Metrics?.Add(RuntimeMetrics.Counter.AuditPlayer);e.checkedPass=coveragePass;e.checkedVersion=e.version;return false;}
            var transform=e.transform??r.transform;var parent=transform.parent;var anchor=e.anchor;
            if(e.coldAuditRemaining!=0)
            {
                // Only anchor-parent/eligibility metadata may wait. Renderer
                // liveness and the actual sibling-group parent retain cadence.
                if(parent==e.parent&&anchor!=null&&HasUnsupportedDriver(e))
                {
                    e.coldAuditRemaining--;Metrics?.Add(RuntimeMetrics.Counter.AuditColdDeferred);
                    auditStudy?.Deferred(e);
                    // Do not dedupe a later direct/pending validation this pass.
                    return false;
                }
                e.coldAuditRemaining=0;
            }
            bool ownerChanged=parent!=e.parent||anchor==null||(ReferenceEquals(anchor,transform)?parent:anchor.parent)!=e.anchorParent;
            if(ownerChanged)
            {
                if(parent!=e.parent)auditStudy?.Change(e,1);auditStudy?.Change(e,2);
                pc?.ReleaseRetainedForMutation(r);
                InvalidateEntry(index);if(boxes[index].valid==1)Eligible[e.kind]--;
                DetachShadowGroups(e);
                DetachDisabledLod(index,e);
                boxes[index].valid=0;RebindOwners(index);e.parent=parent;e.attachedToPlayer=!playerChecked&&r.GetComponentInParent<EFT.Player>(true)!=null;playerChecked=true;MarkBoundsDirty(index);
                AttachShadowGroups(e);
            }
            fullRefresh=true;e.unsupportedRecoveryDriver=HasUnsupportedDriver(e);
            bool eligible=EligibleNow(e);
            if(!eligible||!e.owned&&(!r.enabled||r.forceRenderingOff)&&pc?.HasRetainedHidden(r)!=true)
            {
                Metrics?.Add(RuntimeMetrics.Counter.AuditIneligibleOrDisabled);
                Metrics?.Add(eligible?RuntimeMetrics.Counter.AuditExternalDisabled:RuntimeMetrics.Counter.AuditIneligible);
                if(boxes[index].valid==1||e.owned||e.pending||e.desired)
                {InvalidateEntry(index);if(boxes[index].valid==1)Eligible[e.kind]--;boxes[index].valid=0;MarkBoundsDirty(index);}
                if(coverageAuditScope&&!scheduledColdRecovery&&e.dynamic&&!e.attachedToPlayer&&boxes[index].valid==0&&!e.owned&&!e.pending&&!e.desired&&!e.waiting&&!e.retry&&!e.admitted&&e.anchor!=null&&HasUnsupportedDriver(e))e.coldAuditRemaining=3;
                e.checkedPass=coveragePass;e.checkedVersion=e.version;return false;
            }
            // Unity permits custom world bounds independent of matrix, sharedMesh
            // and localBounds. Unchanged cached geometry cannot skip this read.
            var b=r.bounds;var matrix=r.localToWorldMatrix;var mesh=e.filter==null?null:e.filter.sharedMesh;
            var local=r.localBounds;bool staticBatched=r.isPartOfStaticBatch;
            Metrics?.Add(RuntimeMetrics.Counter.AuditBoundsRead);Metrics?.Add(RuntimeMetrics.Counter.BoundsReads);
            Metrics?.Add(!e.owned&&!e.pending&&!e.desired&&!e.waiting?RuntimeMetrics.Counter.AuditColdBoundsRead:RuntimeMetrics.Counter.AuditActiveProofBoundsRead);
            if(ownerChanged||matrix!=e.matrix||parent!=e.parent){if(!playerChecked)e.attachedToPlayer=r.GetComponentInParent<EFT.Player>(true)!=null;if(e.attachedToPlayer)eligible=false;}
            uint valid=mesh!=null&&eligible?1u:0u;
            bool axesChanged=orientedBounds&&(!local.Equals(e.localBounds)||staticBatched!=e.staticBatched);
            if(ownerChanged||matrix!=e.matrix||parent!=e.parent||mesh!=e.mesh||!b.Equals(e.rawBounds)||axesChanged||valid!=boxes[index].valid)
            {
                if(matrix!=e.matrix||parent!=e.parent||mesh!=e.mesh||!b.Equals(e.rawBounds)||axesChanged)pc?.ReleaseRetainedForMutation(r);
                if(auditStudy!=null&&(matrix!=e.matrix||mesh!=e.mesh||!b.Equals(e.rawBounds)||axesChanged))auditStudy.Change(e,3);
                var tested=boxes[index];var volume=new Bounds(tested.center,tested.extent*2);
                bool smallTag=smallDistanceEnabled&&b.extents.magnitude*2<=smallDiameter;
                // Proof belongs to the tested world-space volume. Ordinary
                // movement inside that volume does not invalidate occlusion of
                // the entire region. Mesh/owner/eligibility changes still do.
                // AABB containment cannot retain a changed oriented proof.
                bool withinProof=!e.orientedBox&&!axesChanged&&!ownerChanged&&mesh==e.mesh&&valid==1&&tested.valid==1&&volume.Contains(b.min)&&volume.Contains(b.max)&&((tested.tag&256u)!=0)==smallTag;
                if(withinProof)
                {Metrics?.Add(RuntimeMetrics.Counter.AuditWithinProof);e.matrix=matrix;e.parent=parent;UpdateShadowBounds(index,b,local,staticBatched);e.checkedPass=coveragePass;e.checkedVersion=e.version;return true;}
                if(!ownerChanged){InvalidateEntry(index);if(boxes[index].valid==1)Eligible[e.kind]--;}
                e.matrix=matrix;e.parent=parent;e.mesh=mesh;UpdateShadowBounds(index,b,local,staticBatched);boxes[index]=MakeBox(e,b);boxes[index].valid=valid;
                if(valid==1){Eligible[e.kind]++;eligibleLayerMask|=1<<(e.gameObject??r.gameObject).layer;}MarkBoundsDirty(index);
                Metrics?.Add(RuntimeMetrics.Counter.AuditRebuilt);
            }
            else Metrics?.Add(RuntimeMetrics.Counter.AuditUnchanged);
            e.localBounds=local;e.staticBatched=staticBatched;
            auditStudy?.Query(e,boxes[index].valid);
            e.checkedPass=coveragePass;e.checkedVersion=e.version;return true;
            }
            finally
            {
                if(fullRefresh)e.coldRecoveryWake=false;
                // Never-cold supported entries cannot change lanes; membership events synchronize separately.
                if(ColdRecoveryEnabled&&(e.unsupportedRecoveryDriver||e.coldRecoveryNode!=null))SyncAuditLane(index);
            }
        }
        bool ValidatePendingGeometry(int index)
        {
            var e=entries[index];if(!e.dynamic)return true;
            long start=Stopwatch.GetTimestamp();int version=e.version;
            try{if(RejectPlayerAncestry(index))return false;RefreshDynamicEntry(index);return !e.retired&&e.version==version&&boxes[index].valid==1;}
            finally{double elapsed=MillisecondsSince(start);CoverageMs+=elapsed;Metrics?.Duration(RuntimeMetrics.Counter.CoverageMs,elapsed);Metrics?.Add(RuntimeMetrics.Counter.CoverageCalls);}
        }
        bool RejectPlayerAncestry(int index)
        {
            var e=entries[index];if(e.renderer==null)return true;
            bool player=e.renderer.GetComponentInParent<EFT.Player>(true)!=null;
            if(player)
            {
                pc?.ReleaseRetainedForMutation(e.renderer);
                DetachDisabledLod(index,e);
                if(!e.attachedToPlayer||e.owned||e.pending||e.desired||boxes[index].valid==1)
                {InvalidateEntry(index);if(boxes[index].valid==1)Eligible[e.kind]--;boxes[index].valid=0;MarkBoundsDirty(index);}
                e.attachedToPlayer=true;return true;
            }
            if(e.attachedToPlayer)
            {
                InvalidateEntry(index);if(boxes[index].valid==1)Eligible[e.kind]--;boxes[index].valid=0;
                e.attachedToPlayer=false;RebindOwners(index);MarkBoundsDirty(index);
            }
            return false;
        }
        void ValidateCoverageResult(Slot slot)
        {
            if(slot.coverageRecorded)
            {
                // Mutations mark all captured packets synchronously, including
                // busy readbacks and retained data. No full dynamic sweep.
                foreach(int index in slot.invalidatedEntries)GuardCoverageLane(slot,index);
                if(slot.ranged)
                    for(int index=slot.sourceBoxCount;index<entries.Count;index++)GuardCoverageLane(slot,index);
                return;
            }
            // Legacy isolated fixtures construct versioned packets directly.
            foreach(int index in dynamicEntries)
            {
                var e=entries[index];if(slot.entryVersions!=null&&slot.entryVersions[index]==e.version)continue;
                GuardCoverageLane(slot,index);
            }
        }
        void GuardCoverageLane(Slot slot,int index)
        {
            int local=PacketLocalWord(slot,index/4);if(local<0)return;
            int word=4+local,shift=(index&3)*8;
            if(word>=slot.data.Length)return;
            slot.data[word]=(slot.data[word]&~(255u<<shift))|((22u<<2|2u)<<shift);
        }
        void InvalidateCoveragePackets(int index)
        {
            if(snapshotActive)snapshot.invalidatedEntries.Add(index);
            if(slots==null)return;
            foreach(var slot in slots)if(slot!=null&&slot.coverageRecorded&&PacketLocalWord(slot,index/4)>=0)slot.invalidatedEntries.Add(index);
        }
        void SnapshotCoverage(Slot slot)
        {
            slot.invalidatedEntries.Clear();slot.coverageRecorded=true;
            // Version snapshots are diagnostic-only. Normal gameplay neither
            // walks dynamicEntries here nor allocates a version array.
            slot.versionSnapshotValid=trace!=null;
            if(!slot.versionSnapshotValid)return;
            if(slot.entryVersions==null)slot.entryVersions=new int[boxes.Length];
            foreach(int index in dynamicEntries)slot.entryVersions[index]=entries[index].version;
        }
    }
}
