using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Box { internal Vector3 center; internal uint valid; internal Vector3 extent; internal uint tag; }
        sealed partial class Entry
        {
            internal MeshRenderer renderer; internal Matrix4x4 matrix; internal byte kind; internal bool pc,proxy,owned;
            internal bool oldForce; internal ShadowCastingMode oldShadow,appliedShadow; internal int ownedIndex;
            // This owned hide was applied by FTC writing enabled=false (PC detail with no other enabled writer): removes the renderer from Unity's cull scene, unlike forceRenderingOff.
            internal bool disabledHide;
            internal bool desired,retry,sky,waiting,admitted; internal int desiredIndex,retryIndex,waitingIndex,occludedSamples;
            internal bool pending;internal int pendingPrevious=-1,pendingNext=-1,pendingGeneration,pendingVersion,version=1;
            internal float nextStatusCheck;
        }
        sealed partial class Slot
        {
            internal ComputeBuffer buffer; internal uint[] data; internal Action<AsyncGPUReadbackRequest> callback;
            internal bool busy,ready; internal int frame,token,generation; internal Vector3 position; internal Quaternion rotation;
            internal Matrix4x4 projection,queryProjection; internal bool flipY; internal IntPtr packet;internal int[] entryVersions;
            internal readonly HashSet<int> invalidatedEntries=new HashSet<int>();internal bool coverageRecorded,versionSnapshotValid;
            internal int diagnosticWidth,diagnosticHeight,diagnosticMask;
        }
        readonly Plugin host; Camera camera; readonly ComputeShader shader; readonly PcGeometryGate pc;
        readonly List<Entry> entries=new List<Entry>(); readonly List<int> owned=new List<int>();
        readonly List<int> desired=new List<int>(),retry=new List<int>(),waiting=new List<int>();
        readonly List<RenderTexture> levels=new List<RenderTexture>(); readonly Slot[] slots=new Slot[3];
        readonly Stopwatch watch=new Stopwatch(); readonly int[] sourceSize=new int[2],destSize=new int[2],fullSize=new int[2];
        static readonly int[] hizIds=Enumerable.Range(0,13).Select(i=>Shader.PropertyToID("H"+i)).ToArray();
        static readonly int reversedId=Shader.PropertyToID("Reversed"),sourceTokenId=Shader.PropertyToID("SourceToken"),sourceSizeId=Shader.PropertyToID("SourceSize"),destinationSizeId=Shader.PropertyToID("DestinationSize"),recordSourceId=Shader.PropertyToID("RecordSource");
        static readonly int depthInfoId=Shader.PropertyToID("DepthInfo"),sourceId=Shader.PropertyToID("Source"),destinationId=Shader.PropertyToID("Destination"),fullSizeId=Shader.PropertyToID("FullSize"),boxCountId=Shader.PropertyToID("BoxCount"),levelCountId=Shader.PropertyToID("LevelCount"),topOriginId=Shader.PropertyToID("TopOrigin");
        static readonly int vpId=Shader.PropertyToID("VP"),cameraPositionId=Shader.PropertyToID("CameraPosition"),nearPlaneId=Shader.PropertyToID("NearPlane"),depthBiasId=Shader.PropertyToID("DepthBias"),rasterVpId=Shader.PropertyToID("RasterVP");
        static readonly int depthBiasMaxMetresId=Shader.PropertyToID("DepthBiasMaxMetres"),depthProjectionId=Shader.PropertyToID("DepthProjection");
        static readonly int detailModeId=Shader.PropertyToID("DetailMode"),detailOutputSizeId=Shader.PropertyToID("DetailOutputSize"),detailMinDistanceId=Shader.PropertyToID("DetailMinDistance"),detailMaxDiameterId=Shader.PropertyToID("DetailMaxDiameter"),detailMaxVisibleAreaId=Shader.PropertyToID("DetailMaxVisibleArea"),detailBoundsScaleId=Shader.PropertyToID("DetailBoundsScale"),detailBoundsPaddingId=Shader.PropertyToID("DetailBoundsPadding");
        static readonly int fullDepthId=Shader.PropertyToID("FullDepth"),smallCullDistanceId=Shader.PropertyToID("SmallCullDistance"),boxesId=Shader.PropertyToID("Boxes"),compactId=Shader.PropertyToID("Compact"),packedWordCountId=Shader.PropertyToID("PackedWordCount"),dirtyMaskOffsetId=Shader.PropertyToID("DirtyMaskOffset"),previousVisibilityId=Shader.PropertyToID("PreviousVisibility");
        ComputeBuffer bounds,info; Box[] boxes; int[] applyQueue; GpuTiming timing; CommandBuffer renderCommands;
        VisibilityDeltaCache deltaCache;
        int admissionToken=-1;
        int reservedLayerMask,eligibleLayerMask;
        bool reapplyDesired=true,classificationInvalid,reconfirmDesired,holdNewOcclusion;
        // hideAttempts counts hides actually applied this frame (MaxNewHidesPerFrame); queueVisits counts every dequeued entry (MaxHideQueueVisitsPerFrame).
        int pendingHead=-1,pendingTail=-1,pendingCount,retryCursor,budgetFrame=-1,hideAttempts,queueVisits,statusChecks;
        internal double hideWarmupStartedAt=double.NaN;
        internal bool HideWarmupActive
        {
            get
            {
                double elapsed=Time.realtimeSinceStartupAsDouble-hideWarmupStartedAt;
                return elapsed>=0&&elapsed<(host.StartupHideWarmupSeconds?.Value??0f);
            }
        }
        int width,height,words,mask,generation=1,serial,lastQuery=-1,lastConsumed=-1,auditCursor;
        int copyKernel,reduceKernel,queryKernel; float nextAudit; bool disposed,invalid,applied;
        internal readonly int[] Eligible=new int[3],InFrustum=new int[3],Suppressed=new int[3],AlreadyDisabled=new int[3];
        internal long Submitted,Accepted,Rejected,BusyDrops,ReadbackErrors,StateWrites;
        internal long IncrementalPoseResults;
        internal long HideTransitions,RestoreTransitions;
        internal int LastNewHides,LastNewRestores;
        internal long GameplayCallbacks,OtherCallbacks,OtherRestorations,OtherRestoredRenderers;
        internal int ApplyOperations;
        internal int ChangedRenderers,DecodedWords,ExternalRetries;
        internal int PendingAdmissions=>waiting.Count;
        internal int PendingHides=>pendingCount;
        internal int ExternalDisabledChecks;
        internal int EffectiveConfirmationQueries,NativeJitterCycleFrames;
        bool confirmationObserved;
        bool depthMapping;
        internal double DecodeMs,ApplyMs,OtherRestoreMs;
        internal string OtherCameraName="none";
        Camera lastOtherCamera;
        Camera diagnosticRestoringCamera;
        int diagnosticLines;
        bool diagnosticInactive;
        string diagnosticStaleReason;
        bool DiagnosticAvailable=>diagnosticLines<64;
        void ReportDiagnostic(string message)
        {
            if(!DiagnosticAvailable)return;
            diagnosticLines++;
            // Diagnostics bypass the overlay notice and must never break a restore path. EFT disables
            // UnityEngine.Debug logging, so write through the plugin's BepInEx log source.
            try{host.Diagnostic("Hi-Z diag: "+message+" opticLive="+opticLive+" frame="+Time.frameCount+DisabledLodStatus);}catch{}
        }
        internal int ResultAge,PayloadBytes; internal string Rejection="none";
        internal long ClassificationResets;
        internal float SourceTranslation,SourceRotation,SourceProjectionDelta;
        internal double PrepareMs,ConsumeMs,RegistrationMs,CallbackMs;
        internal double DiscoveryMs,CoverageInitMs,BoundsInitMs,ShadowInitMs,AuditInitMs,GpuInitMs;
        bool preparing,committed;
        internal double ReconcileSeedMs,ShadowFinalizeMs,CommitMs;
        internal double HiZMs=>Frozen?0:timing==null?double.NaN:timing.HiZ;
        internal double QueryMs=>Frozen?0:timing==null?double.NaN:timing.Query;
        internal int TimingDrops=>timing==null?0:timing.Drops;
        internal int TimingInvalid=>timing==null?0:timing.Invalid;
        internal bool Invalid=>invalid;
        internal bool CameraLayoutInvalid=>invalid&&Rejection=="camera layout";
        internal bool Frozen { get; private set; }
        internal int FrozenFrame { get; private set; }
        internal int FrozenToken { get; private set; }
        internal int Count=>entries.Count;
        bool EffectiveDebugVisible=>host.DebugVisible;
        internal bool PreparedCameraMatches(Camera gameplay)=>gameplay!=null&&gameplay==camera&&
            gameplay.pixelWidth==width&&gameplay.pixelHeight==height&&gameplay.cullingMask==mask;
        internal bool PreparedCameraObjectMatches(Camera gameplay)=>gameplay!=null&&gameplay==camera;
        internal bool PreparationCameraAvailable=>camera!=null;
        Queue<int> handoffDirtyEntries;
        void MarkHandoffDirty(int index)
        {
            if(entries[index].handoffDirty)return;
            entries[index].handoffDirty=true;
            if(handoffDirtyEntries==null)handoffDirtyEntries=new Queue<int>();
            handoffDirtyEntries.Enqueue(index);
        }
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        internal VisibilityEngine(Plugin plugin,Camera gameplay,ComputeShader compute,PcGeometryGate gate)
            :this(plugin,gameplay,compute,gate,null) { }
        internal VisibilityEngine(Plugin plugin,Camera gameplay,ComputeShader compute,PcGeometryGate gate,StartupPreparation preparation)
            :this(plugin,gameplay,compute,gate,true)
        {
            try
            {
                var work=PrepareRuntime(preparation);
                while(work.MoveNext()) { }
                CommitPrepared(null);
                preparation?.Cancel();
            }
            catch { preparation?.Cancel();Dispose();throw; }
        }
        internal VisibilityEngine(Plugin plugin,Camera gameplay,ComputeShader compute,PcGeometryGate gate,bool defer)
        {
            host=plugin;camera=gameplay;shader=compute;pc=gate;depthMapping=plugin.FlipDepthY.Value;
            disableLods=host.DisableHiddenLodGroups?.Value??false;
            pc.RetainedLog=host.Report;
            preparing=true;shadowTopologyPreparing=true;
            if(SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D11||!SystemInfo.supportsComputeShaders||!SystemInfo.supportsAsyncGPUReadback)throw new InvalidOperationException("D3D11 compute and async GPU readback required");
            if(camera==null||camera.orthographic||camera.actualRenderingPath!=RenderingPath.DeferredShading)throw new InvalidOperationException("Perspective deferred FPS camera required");
            // Bind only after validation: a throwing constructor leaves no instance to Dispose, so hooks bound earlier would dangle.
            BindPcDetailHooks();
            width=camera.pixelWidth;height=camera.pixelHeight;mask=camera.cullingMask;
        }
        internal System.Collections.IEnumerator PrepareRuntime(StartupPreparation preparation)
        {
            watch.Restart();
            preparation?.SetPhase("Ambient");
            var ambients=Resources.FindObjectsOfTypeAll<AmbientLight>();yield return null;
            foreach(var ambient in ambients)
            { if(PcGeometryGate.SceneObject(ambient))reservedLayerMask|=ambient.CullingMask;yield return null; }
            preparation?.SetPhase("Candidates");
            if(preparation!=null)
            {
                var consume=preparation.ConsumeSteps(this);
                while(consume.MoveNext())yield return null;
            }
            else
                for(int i=0;i<SceneManager.sceneCount;i++)
                {
                    var scene=SceneManager.GetSceneAt(i);
                    if(StartupPreparation.LocationScene(scene))
                        foreach(var root in scene.GetRootGameObjects()){Walk(root.transform,false);yield return null;}
                }
            DiscoveryMs=watch.Elapsed.TotalMilliseconds;double phase=DiscoveryMs;
            preparation?.SetPhase("Coverage");
            var coverage=InitializeCoverageSteps(preparation!=null);
            while(coverage.MoveNext())yield return null;
            CoverageInitMs=watch.Elapsed.TotalMilliseconds-phase;phase=watch.Elapsed.TotalMilliseconds;
            CaptureShadowPolicy();
            if(entries.Count==0)throw new InvalidOperationException("No loaded map renderer registry; wait for raid start");
            preparation?.SetPhase("Storage");
            int capacity=entries.Count+host.DynamicReserve.Value;
            boxes=new Box[capacity];yield return null;
            boxAxes=new BoxAxes[capacity];yield return null;
            applyQueue=new int[capacity];yield return null;
            deltaCache=new VisibilityDeltaCache(capacity);yield return null;
            desired.Capacity=retry.Capacity=waiting.Capacity=owned.Capacity=capacity;
            pc.ReserveHandoffRenderers(entries.Count,siblingShadowProxies?.Count??0);yield return null;
            BoundsInitMs=watch.Elapsed.TotalMilliseconds-phase;phase=watch.Elapsed.TotalMilliseconds;
            preparation?.SetPhase("ShadowTopology");
            yield return null; // Publish even an empty shadow topology as a cancellable phase.
            var shadows=PrepareShadowLods();while(shadows.MoveNext())yield return null;
            ShadowInitMs=watch.Elapsed.TotalMilliseconds-phase;phase=watch.Elapsed.TotalMilliseconds;
            preparation?.SetPhase("Audit");
            InitializeAuditLanes();yield return null;
            AuditInitMs=watch.Elapsed.TotalMilliseconds-phase;phase=watch.Elapsed.TotalMilliseconds;
            preparation?.SetPhase("GPU");
            bounds=new ComputeBuffer(capacity,32);yield return null;
            axesBounds=new ComputeBuffer(capacity,48);yield return null;
            EnsureHeldMask();yield return null;
            info=new ComputeBuffer(4,4);yield return null;
            compactWords=4+(capacity+3)/4;
            gpuChanges=host.ChangeDetection?.Value==ChangeDetectionMode.ExperimentalGpuWordMask;
            dirtyMaskWords=((compactWords-4)+31)/32;
            words=compactWords+(gpuChanges?1+dirtyMaskWords:0);PayloadBytes=words*4;
            if(gpuChanges)
            {
                changeKernel=shader.FindKernel("MarkChangedWords");
                previousVisibility=new ComputeBuffer(compactWords-3,4);previousVisibility.SetData(new uint[compactWords-3]);yield return null;
            }
            for(int i=0;i<slots.Length;i++)
            {
                var slot=new Slot();slots[i]=slot;slot.buffer=new ComputeBuffer(words,4);
                slot.data=new uint[words];slot.buffer.SetData(slot.data);slot.packet=Marshal.AllocHGlobal(8);slot.callback=r=>Read(slot,r);
                yield return null;
            }
            var hierarchy=PrepareCameraHierarchySteps();
            while(hierarchy.MoveNext())yield return null;
            if(levels.Count>13)throw new InvalidOperationException("Viewport exceeds hierarchy capacity");
            copyKernel=shader.FindKernel("CopyDepth");reduceKernel=shader.FindKernel("ReduceDepth");queryKernel=shader.FindKernel("TestCompact");yield return null;
            if(host.GpuTimers.Value)try{timing=new GpuTiming(host.Directory,levels[0]);}catch(Exception ex){host.Report("GPU timing unavailable: "+ex.Message);}
            renderCommands=new CommandBuffer{name="Tarkov HiZ compact"};
            GpuInitMs=watch.Elapsed.TotalMilliseconds-phase;RegistrationMs=watch.Elapsed.TotalMilliseconds;
        }
        System.Collections.IEnumerator PrepareCameraHierarchySteps()
        {
            int w=width,h=height;
            do
            {
                w=(w+1)/2;h=(h+1)/2;
                var rt=new RenderTexture(w,h,0,RenderTextureFormat.RFloat,RenderTextureReadWrite.Linear){name="FuckThisCulling",enableRandomWrite=true,filterMode=FilterMode.Point};
                levels.Add(rt);if(!rt.Create())throw new InvalidOperationException("HiZ allocation failed");
                yield return null;
            }while(w>1||h>1);
        }
        internal System.Collections.IEnumerator RefreshPreparedCameraSteps(Camera gameplay)
        {
            if(gameplay==null||gameplay.orthographic||gameplay.actualRenderingPath!=RenderingPath.DeferredShading)
                throw new InvalidOperationException("Perspective deferred FPS camera required");
            // Registry, bounds buffers and ownership survive a camera replacement.
            bool active=!preparing;
            if(active)
            {
                RestoreAll();DiscardPendingResults();
                if(slots.Any(slot=>slot!=null&&slot.busy))AsyncGPUReadback.WaitAllRequests();
                if(camera!=null&&renderCommands!=null)camera.RemoveCommandBuffer(CameraEvent.BeforeReflections,renderCommands);
                if(snapshotDepth!=null){snapshotDepth.Release();UnityEngine.Object.Destroy(snapshotDepth);snapshotDepth=null;}
            }
            // Loading/handoff has never dispatched queries or attached camera commands.
            camera=gameplay;width=gameplay.pixelWidth;height=gameplay.pixelHeight;mask=gameplay.cullingMask;
            ResetActorMaskForCamera();
            detailOutputSize=DetailDisplaySize();
            foreach(var rt in levels){rt.Release();UnityEngine.Object.Destroy(rt);}
            levels.Clear();timing?.Dispose();timing=null;renderCommands?.Clear();
            var work=PrepareCameraHierarchySteps();while(work.MoveNext())yield return null;
            if(levels.Count>13)throw new InvalidOperationException("Viewport exceeds hierarchy capacity");
            if(host.GpuTimers.Value)try{timing=new GpuTiming(host.Directory,levels[0]);}catch(Exception ex){host.Report("GPU timing unavailable: "+ex.Message);}
            if(active)
            {
                invalid=false;ResetClassification();
                for(int i=0;i<entries.Count;i++)
                {
                    var entry=entries[i];if(entry.retired)continue;
                    if(boxes[i].valid==1)Eligible[entry.kind]--;
                    boxes[i]=MakeBox(entry,entry.rawBounds);if(boxes[i].valid==1)Eligible[entry.kind]++;
                    MarkBoundsDirty(i);
                    yield return null;
                }
                AttachCameraCommands();
            }
        }
        internal System.Collections.IEnumerator AbsorbPreparedMutationsSteps(CoverageLifecycle hooks)
        {
            var owners=new List<Component>(hooks.ChangedOwners);
            var renderers=new List<MeshRenderer>(hooks.ChangedRenderers);
            hooks.ChangedOwners.Clear();hooks.ChangedRenderers.Clear();
            foreach(var renderer in renderers)
            {
                if(!ReferenceEquals(renderer,null)&&rendererIndex.TryGetValue(renderer,out int index))
                { MarkHandoffDirty(index);hooks.RevalidatedEntries++; }
                yield return null;
            }
            foreach(var owner in owners)
            {
                if(owner==null){yield return null;continue;}
                if(hooks.Retiring(owner)){BeforeOwnerMutation(owner,true);yield return null;continue;}
                // Keep a resumable local walk: newly spawned loot need not have existed
                // in the original map/loot snapshot. Never traverse player equipment.
                if(PcGeometryGate.SceneObject(owner)&&owner.GetComponentInParent<EFT.Player>(true)==null)
                {
                    var additions=new StartupPreparation();
                    try
                    {
                        additions.AddRoot(owner.transform,false);
                        while(!additions.Complete){additions.Advance(0);yield return null;}
                        var consume=additions.ConsumeSteps(this);
                        while(consume.MoveNext())yield return null;
                    }
                    finally { additions.Cancel(); }
                }
                // Mutations arriving after this finite snapshot are serviced by the
                // existing active owner queue, not a startup quiescence requirement.
                AfterOwnerMutation(owner,true);
                yield return null;
            }
        }
        internal System.Collections.IEnumerator RefreshPcMembershipSteps()
        {
            shadowTopologyPreparing=true;
            if(committed)RestoreAll();
            ResetDisabledLodShadowStates();
            preparedShadowStates?.Clear();shadowRendererGroups=null;siblingShadowGroups=null;siblingRootShadowGroup=null;
            ShadowLodGroups=ShadowLodsSuppressed=SiblingShadowGroups=SiblingShadowSuppressed=0;
            foreach(var entry in entries){entry.shadowGroups=null;entry.shadowPreservedSize=false;yield return null;}
            foreach(var renderer in pc.Owned)
            {
                if(renderer is MeshRenderer mesh&&mesh!=null&&!scanSeen.Contains(mesh)&&mesh.GetComponentInParent<EFT.Player>(true)==null)
                {
                    var filter=mesh.GetComponent<MeshFilter>();var materials=mesh.sharedMaterials;
                    if(filter!=null&&filter.sharedMesh!=null&&ValidMaterials(materials)&&mesh.shadowCastingMode!=ShadowCastingMode.ShadowsOnly)
                        AddCandidate(mesh,filter,materials);
                }
                yield return null;
            }
            for(int i=0;i<entries.Count;i++)
            {
                var entry=entries[i];
                bool ownedNow=pc.Owned.Contains(entry.renderer),proxyNow=pc.Proxies.Contains(entry.renderer);
                if(entry.pc!=ownedNow||entry.proxy!=proxyNow)
                {
                    entry.pc=ownedNow;entry.proxy=proxyNow;MarkHandoffDirty(i);
                    if(committed){InvalidateEntry(i);if(boxes[i].valid==1)Eligible[entry.kind]--;boxes[i]=MakeBox(entry,entry.rawBounds);if(boxes[i].valid==1)Eligible[entry.kind]++;MarkBoundsDirty(i);}
                }
                yield return null;
            }
            var work=PrepareShadowLods();while(work.MoveNext())yield return null;
        }
        internal void CommitPrepared(CoverageLifecycle hooks)
        {
            try
            {
                if(camera==null||camera.orthographic||camera.actualRenderingPath!=RenderingPath.DeferredShading||
                    camera.pixelWidth!=width||camera.pixelHeight!=height||camera.cullingMask!=mask)
                    throw new InvalidOperationException("Prepared gameplay camera layout changed");
                committed=true; // Roll back even a failure halfway through seeding/attachment.
                var clock=Stopwatch.StartNew();
                ReconcileSeed();
                ReconcileSeedMs=clock.Elapsed.TotalMilliseconds;clock.Restart();
                ShadowFinalize();
                ShadowFinalizeMs=clock.Elapsed.TotalMilliseconds;clock.Restart();
                Commit(hooks);
                host.Report($"Registered {entries.Count} candidates; eligible mesh/tree/pane={Eligible[0]}/{Eligible[1]}/{Eligible[2]}; prepared registration {RegistrationMs:F1} ms, payload {PayloadBytes} B");
                CommitMs=clock.Elapsed.TotalMilliseconds;
            }
            catch { Dispose();throw; }
        }
        internal void BeginPreparedHandoff(CoverageLifecycle hooks)
        {
            committed=true; // Partial seeding owns flags and must be synchronously disposable.
            if(hooks!=null)
            {
                coverageLifecycle=hooks;
                hooks.AttachHandoff(BeforeHandoffMutation,AfterHandoffMutation,Fail);
            }
        }
        void BeforeHandoffMutation(Component owner,bool retire)
        {
            if(disposed||ReferenceEquals(owner,null))return;
            foreach(int index in OwnerIndices(owner))MarkHandoffDirty(index);
            BeforeOwnerMutation(owner,retire);
        }
        void AfterHandoffMutation(Component owner,bool initialized)
        {
            if(disposed||owner==null)return;
            // Init/reparent can adopt already tracked renderers after its prefix.
            foreach(int index in OwnerIndices(owner))
            {
                MarkHandoffDirty(index);
                InvalidateEntry(index);
            }
            AfterOwnerMutation(owner,initialized);
        }
        internal System.Collections.IEnumerator SnapshotRendererSteps()
        {
            foreach(var entry in entries)
            { pc.CaptureRendererBaseline(entry.renderer);yield return null; }
            if(preparedShadowStates!=null)
                foreach(var state in preparedShadowStates)
                {
                    pc.CaptureRendererBaseline(state.renderer);
                    state.handoffBaselineCaptured=true;
                    state.handoffEligible=state.renderer!=null&&state.renderer.enabled&&!state.renderer.forceRenderingOff;
                    yield return null;
                }
        }
        void ReconcileSeed()
        {
            var work=ReconcileSeedSteps(false);while(work.MoveNext()) { }
            work=ReconcileSeedSteps(true);while(work.MoveNext()) { }
            // Match the sliced path: only after late claims drain do omissions become retained.
            pc.RestoreUnclaimedStartupVisibility();
        }
        internal System.Collections.IEnumerator ReconcileSeedSteps(bool dirtyOnly)
        {
            shadowTopologyPreparing=true;
            nativeGlassActive=WindowsManager.Instance!=null&&WindowsManager.Instance.isActiveAndEnabled;
            CaptureShadowPolicy();
            if(dirtyOnly)
            {
                int remaining=handoffDirtyEntries?.Count??0;
                while(remaining-->0)
                {
                    int index=handoffDirtyEntries.Dequeue();
                    if(entries[index].handoffDirty)ReconcileSeedEntry(index);
                    yield return null;
                }
            }
            else for(int i=0;i<entries.Count;i++){ReconcileSeedEntry(i);yield return null;}
        }
        void ReconcileSeedEntry(int i)
        {
            var e=entries[i];
            bool changed=e.handoffDirty;e.handoffDirty=false;
            if(e.retired)return;
            if(e.renderer==null||e.filter==null||e.filter.sharedMesh==null){RetireEntry(i);return;}
            if(e.handoffSeeded)
            {
                InvalidateEntry(i);
                if(boxes[i].valid==1)Eligible[e.kind]--;
            }
            e.pc=pc.Owned.Contains(e.renderer);e.proxy=pc.Proxies.Contains(e.renderer);
            var matrix=e.renderer.localToWorldMatrix;
            var parent=e.transform.parent;var mesh=e.filter.sharedMesh;
            var local=e.renderer.localBounds;bool staticBatched=e.renderer.isPartOfStaticBatch;
            bool ownersChanged=changed||NeedsOwnerRevalidation(e);
            if(ownersChanged)
            {
                bool wasDynamic=e.dynamic;
                DetachShadowGroups(e);RebindOwners(i);
                ClassifyOwners(e);e.parent=parent;
                if(e.dynamic&&!wasDynamic){e.dynamicIndex=dynamicEntries.Count;dynamicEntries.Add(i);}
                else if(!e.dynamic&&wasDynamic)
                {
                    int tail=dynamicEntries[dynamicEntries.Count-1];
                    dynamicEntries[e.dynamicIndex]=tail;entries[tail].dynamicIndex=e.dynamicIndex;
                    dynamicEntries.RemoveAt(dynamicEntries.Count-1);
                }
                e.attachedToPlayer=e.renderer.GetComponentInParent<EFT.Player>(true)!=null;
                AttachShadowGroups(e);SyncCoverageAudit(i);
            }
            if(e.dynamic||ownersChanged||parent!=e.parent||matrix!=e.matrix||mesh!=e.mesh||orientedBounds&&(!local.Equals(e.localBounds)||staticBatched!=e.staticBatched))
            {
                UpdateShadowBounds(i,e.renderer.bounds,local,staticBatched);e.matrix=matrix;e.parent=parent;e.mesh=mesh;
            }
            e.startupCandidate=pc.HasStartupHidden(e.renderer)||pc.HasRetainedHidden(e.renderer);
            boxes[i]=MakeBox(e,e.rawBounds);e.lastState=3;
            if(mesh==null)boxes[i].valid=0;
            deltaCache.Configure(i,e.kind,boxes[i].valid==1);SyncPcFollow(i);
            if(boxes[i].valid==1){Eligible[e.kind]++;eligibleLayerMask|=1<<e.gameObject.layer;}
            SeedStartupVisibility(i);SyncAuditLane(i);e.handoffSeeded=true;
        }
        void ShadowFinalize() { FinalizePreparedShadows(); }
        internal System.Collections.IEnumerator ShadowFinalizeSteps()=>FinalizePreparedShadowSteps();
        internal void CommitHandoff(CoverageLifecycle hooks)
        {
            if(!PreparedCameraMatches(camera)||camera.orthographic||camera.actualRenderingPath!=RenderingPath.DeferredShading)
                throw new InvalidOperationException("Prepared gameplay camera layout changed");
            DiscardPendingResults(); // Fresh query/camera generation; loading depth has never been attached.
            Commit(hooks);
            host.Report($"Registered {entries.Count} candidates; eligible mesh/tree/pane={Eligible[0]}/{Eligible[1]}/{Eligible[2]}; prepared registration {RegistrationMs:F1} ms, payload {PayloadBytes} B");
        }
        void Commit(CoverageLifecycle hooks)
        {
            depthMapping=host.FlipDepthY.Value;
            deltaCache.EnableActionFiltering();classificationCacheReady=true;deltaCache.PrimeOutside();
            bounds.SetData(boxes);
            for(int i=0;i<entries.Count;i++)boxAxes[i]=entries[i].axes;
            axesBounds.SetData(boxAxes);
            if(hooks!=null){coverageLifecycle=hooks;hooks.Attach(BeforeOwnerMutation,AfterOwnerMutation,Fail);}
            else if(coverageLifecycle==null)coverageLifecycle=new CoverageLifecycle(BeforeOwnerMutation,AfterOwnerMutation,Fail);
            AttachCameraCommands();
            Camera.onPreCull+=PreCull;Camera.onPreRender+=PreRender;Camera.onPostRender+=PostRender;
            preparing=false;AttachAuditPopulation(Metrics);
            hideWarmupStartedAt=Time.realtimeSinceStartupAsDouble;
        }
        void AttachCameraCommands()
        {
            var original=camera.GetCommandBuffers(CameraEvent.BeforeReflections);
            bool attached=false;
            try
            {
                foreach(var cb in original)camera.RemoveCommandBuffer(CameraEvent.BeforeReflections,cb);
                camera.AddCommandBuffer(CameraEvent.BeforeReflections,renderCommands);
                foreach(var cb in original)camera.AddCommandBuffer(CameraEvent.BeforeReflections,cb);
                attached=true;
            }
            finally
            {
                if(!attached&&camera!=null)
                {
                    camera.RemoveCommandBuffer(CameraEvent.BeforeReflections,renderCommands);
                    foreach(var cb in original)camera.RemoveCommandBuffer(CameraEvent.BeforeReflections,cb);
                    foreach(var cb in original)camera.AddCommandBuffer(CameraEvent.BeforeReflections,cb);
                }
            }
        }
        static bool Glass(Material m)=>m!=null&&m.shader!=null&&(m.shader.name=="Global Fog/Transparent Reflective Specular"||(m.shader.name=="FogSix/Glass/Transparent Reflective Specular"&&m.HasProperty("_FogSixGlass")));
        void Walk(Transform t,bool blocked)
        {
            var preparation=new StartupPreparation();preparation.AddRoot(t,blocked);
            while(!preparation.Complete)preparation.Advance(double.MaxValue);
            ConsumePrepared(preparation);
        }
        bool EligibleNow(Entry e)
        {
            var reason=EligibilityReason(e,true);
            auditStudy?.Policy(e,reason);
            return reason==AuditReason.Eligible;
        }
        AuditReason EligibilityReason(Entry e,bool count)
        {
            var metrics=count?Metrics:null;
            if(e.retired){metrics?.Add(RuntimeMetrics.Counter.EligibilityRetired);return AuditReason.Retired;}
            if(e.renderer==null){metrics?.Add(RuntimeMetrics.Counter.EligibilityMissingRenderer);return AuditReason.MissingRenderer;}
            if(e.proxy){metrics?.Add(RuntimeMetrics.Counter.EligibilityProxy);return AuditReason.Proxy;}
            if(e.sky){metrics?.Add(RuntimeMetrics.Counter.EligibilitySky);return AuditReason.Sky;}
            var coverage=CoverageReason(e,count);
            if(coverage!=AuditReason.Eligible){metrics?.Add(RuntimeMetrics.Counter.EligibilityCoverage);return coverage;}
            var gameObject=e.gameObject??e.renderer.gameObject;if(!gameObject.activeInHierarchy){metrics?.Add(RuntimeMetrics.Counter.EligibilityInactive);return AuditReason.Inactive;}
            int layer=1<<gameObject.layer;
            if((mask&layer)==0||(reservedLayerMask&layer)!=0){metrics?.Add(RuntimeMetrics.Counter.EligibilityLayer);return AuditReason.Layer;}
            bool eligible=(preparing||host.Mode==TestMode.D)&&(e.kind!=2||host.IncludePanes.Value);
            metrics?.Add(eligible?RuntimeMetrics.Counter.EligibilityAccepted:RuntimeMetrics.Counter.EligibilityPolicy);return eligible?AuditReason.Eligible:AuditReason.Policy;
        }
        void Restore(int index)
        {
            var e=entries[index];if(!e.owned)return;
            if(e.behindHide)EndBehindHide(index,e);
            DisabledLodOwned(index,false);
            var r=e.renderer;
            if(r!=null)
            {
                RestoreStartupFlags(e,r);
                // Relinquish a property if another owner has changed it in the meantime.
                if(r.shadowCastingMode==e.appliedShadow&&e.appliedShadow!=e.oldShadow){r.shadowCastingMode=e.oldShadow;StateWrites++;}
                // A disabled hide never wrote forceRenderingOff; undo only our own enabled=false, relinquish if someone re-enabled it.
                if(e.disabledHide){if(!r.enabled){r.enabled=true;StateWrites++;}}
                else if(!e.oldForce&&r.forceRenderingOff&&e.appliedShadow==e.oldShadow){r.forceRenderingOff=false;StateWrites++;}
            }
            e.disabledHide=false;e.owned=false;SyncHeldBit(index);
            auditStudy?.Change(e,6);
            ShadowOwnershipChanged(e,false);
            if(deltaCache!=null&&deltaCache.GetRawState(index)==3)e.admitted=false;
            deltaCache?.SetOwned(index,false);Suppressed[e.kind]--;RestoreTransitions++;
            int tail=owned[owned.Count-1];owned[e.ownedIndex]=tail;entries[tail].ownedIndex=e.ownedIndex;owned.RemoveAt(owned.Count-1);
            SyncAuditLane(index);
        }
        void DiscardPendingResults()
        {DiscardPacketGeneration(true);}
        void DiscardPacketGeneration(bool resetClassification)
        {
            lastDecodedToken=-1;
            ResetStagedQueries();
            generation++;
            classificationInvalid|=resetClassification;
            foreach(var slot in slots)if(slot!=null)slot.ready=false;
            retained=null;lastConsumed=-1;applied=false;
            renderCommands?.Clear();
        }
        internal string ToggleFreeze()
        {
            if(Frozen)
            {
                Frozen=false;DiscardPacketGeneration(false);ClearPendingHides();reapplyDesired=true;
                Rejection="awaiting fresh result";
                return "Hi-Z resumed; holding visibility while waiting for a fresh result";
            }
            if(disposed||invalid||!applied||retained==null)
                return "Freeze needs an applied Hi-Z result; enable Hi-Z culling and let it run at a stable view first";
            // Hold actual current flags, not a future in-flight GPU result. Packets
            // and buffers remain alive until their existing readbacks retire.
            FrozenFrame=retained.frame;FrozenToken=retained.token;Frozen=true;
            DiscardPacketGeneration(false);
            ClearPendingHides();
            PrepareMs=ConsumeMs=CallbackMs=DecodeMs=ApplyMs=0;ApplyOperations=LastNewHides=LastNewRestores=ChangedRenderers=DecodedWords=ExternalRetries=0;
            ClearConsumerPhases();
            Rejection="frozen snapshot";
            return $"Hi-Z FROZEN at query {FrozenToken}, frame {FrozenFrame}; move freely to inspect. Use the Controls freeze button to resume, or turn off Enable HiZ culling to restore vanilla";
        }
        internal void RestoreAll()
        {
            ReleaseAllDisabledLods(true);
            if(Frozen){Frozen=false;DiscardPendingResults();}
            applied=false;reapplyDesired=true;expiredRequeue?.Clear();ClearPendingHides();
            while(owned.Count>0){int index=owned[owned.Count-1];bool behind=entries[index].behindHide;Restore(index);if(behind){BehindRequeue(index);if(!entries[index].behindQueued)BehindHandBack(index);}}
            RestoreSiblingShadowProxies();
            RequeueRestoredDisabledLods();
        }
        void ResetClassification()
        {
            ClassificationResets++;
            classificationInvalid=false;
            reconfirmDesired=false;
            deltaCache?.Reset();
            ClearPendingHides();ClearBehindQueue();
            admissionToken=-1;
            foreach(int index in desired){var e=entries[index];e.desired=e.admitted=false;SyncHeldBit(index);e.occludedSamples=0;SyncAuditLane(index);}
            foreach(int index in retry){entries[index].retry=false;SyncAuditLane(index);}
            foreach(int index in waiting){entries[index].waiting=false;SyncAuditLane(index);}
            desired.Clear();retry.Clear();waiting.Clear();
            ResetConfirmationQueue();
            Array.Clear(InFrustum,0,3);Array.Clear(AlreadyDisabled,0,3);
            foreach(var e in entries)e.lastState=255;
            reapplyDesired=true;expiredRequeue?.Clear();retryCursor=0;
        }
        void AddDesired(int index)
        {
            var e=entries[index];if(e.desired)return;
            e.desired=true;SyncHeldBit(index);e.desiredIndex=desired.Count;desired.Add(index);
            SyncAuditLane(index);
        }
        void RemoveDesired(int index)
        {
            var e=entries[index];if(!e.desired)return;
            int tail=desired[desired.Count-1];desired[e.desiredIndex]=tail;entries[tail].desiredIndex=e.desiredIndex;
            desired.RemoveAt(desired.Count-1);e.desired=false;SyncHeldBit(index);SyncAuditLane(index);
        }
        void AddRetry(int index)
        {
            var e=entries[index];if(e.retry)return;
            e.retry=true;e.retryIndex=retry.Count;e.nextStatusCheck=Time.unscaledTime+.25f;retry.Add(index);AlreadyDisabled[e.kind]++;
            SyncAuditLane(index);
        }
        void RemoveRetry(int index)
        {
            var e=entries[index];if(!e.retry)return;
            int tail=retry[retry.Count-1];retry[e.retryIndex]=tail;entries[tail].retryIndex=e.retryIndex;
            retry.RemoveAt(retry.Count-1);e.retry=false;AlreadyDisabled[e.kind]--;SyncAuditLane(index);
        }
        void ApplyHide(int index)
        {
            Hide(index);
            if(entries[index].owned)RemoveRetry(index);else AddRetry(index);
        }
        void QueueHide(int index)
        {
            var e=entries[index];if(e.pending||e.owned||e.retry||!e.desired||!e.admitted)return;
            if(deltaCache!=null&&deltaCache.GetRawState(index)==3)return;
            e.pending=true;e.pendingGeneration=generation;e.pendingVersion=e.version;
            var metrics=Metrics;if(metrics!=null){e.metricSession=metrics.Id;e.metricEnqueueFrame=metrics.CurrentFrame;metrics.Add(RuntimeMetrics.Counter.HideQueued);}
            e.pendingPrevious=pendingTail;e.pendingNext=-1;
            if(pendingTail>=0)entries[pendingTail].pendingNext=index;else pendingHead=index;
            pendingTail=index;pendingCount++;
            SyncAuditLane(index);
        }
        void CancelHide(int index,bool dequeued=false)
        {
            var e=entries[index];if(!e.pending)return;
            Metrics?.Add(dequeued?RuntimeMetrics.Counter.HideDequeued:RuntimeMetrics.Counter.HideCancelled);
            if(e.pendingPrevious>=0)entries[e.pendingPrevious].pendingNext=e.pendingNext;else pendingHead=e.pendingNext;
            if(e.pendingNext>=0)entries[e.pendingNext].pendingPrevious=e.pendingPrevious;else pendingTail=e.pendingPrevious;
            e.pending=false;e.pendingPrevious=e.pendingNext=-1;pendingCount--;SyncAuditLane(index);
        }
        void ClearPendingHides(){while(pendingCount>0)CancelHide(pendingHead);pendingHead=pendingTail=-1;}
        void PumpSuppression(bool debugVisible)
        {
            if(!debugVisible&&!holdNewOcclusion)DrainTimedConfirmations();
            ApplyTimedSuppression(debugVisible);
        }
        void PumpSuppressionOnly(bool debugVisible)
        {
            if(debugVisible){RestoreAllMeasured();return;}
            if(holdNewOcclusion)return;
            if(reapplyDesired)
            {
                Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeuePasses);Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeueVisits,desired.Count);
                foreach(int index in desired)QueueHide(index);
                reapplyDesired=false;expiredRequeue?.Clear();
            }
            else if(expiredRequeue!=null&&expiredRequeue.Count>0)
            {
                // Age expiry re-queues only what it restored; QueueHide revalidates desire/admission.
                Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeuePasses);Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeueVisits,expiredRequeue.Count);
                foreach(int index in expiredRequeue)if(index<entries.Count)QueueHide(index);
                expiredRequeue.Clear();
            }
            BeginSuppressionBudget();
            int checkBudget=host.DisabledCheckBudget?.Value??32,hideBudget=StagedHideBudget,visitBudget=StagedQueueVisitBudget;
            // Observe a bounded set for external re-enabling. A still-disabled
            // renderer never calls Hide and never counts as an apply operation.
            int inspect=Math.Min(retry.Count,Math.Max(0,checkBudget-statusChecks));
            var retryMetrics=Metrics;long retryStart=retryMetrics?.Begin()??0;
            for(int checkedEntry=0;checkedEntry<inspect&&retry.Count>0;checkedEntry++)
            {
                if(retryCursor>=retry.Count)retryCursor=0;
                int index=retry[retryCursor];var e=entries[index];statusChecks++;
                if(!e.desired||!e.admitted){RemoveRetry(index);continue;}
                if(Time.unscaledTime<e.nextStatusCheck){retryCursor++;continue;}
                e.nextStatusCheck=Time.unscaledTime+.25f;ExternalDisabledChecks++;
                var r=e.renderer;
                if(r!=null&&r.enabled&&!r.forceRenderingOff&&(e.gameObject??r.gameObject).activeInHierarchy)
                {RemoveRetry(index);QueueHide(index);}
                else retryCursor++;
            }
            if(retryMetrics!=null){retryMetrics.Elapsed(RuntimeMetrics.Counter.RetryMs,retryStart);retryMetrics.Add(RuntimeMetrics.Counter.RetryPasses);}
            // Stale, invalid or externally disabled entries cost a visit but not the apply budget, so the queue drains fast to real hides.
            while(pendingHead>=0&&hideAttempts<hideBudget&&queueVisits<visitBudget)
            {
                int index=pendingHead;var e=entries[index];
                bool valid=e.pendingGeneration==generation&&e.pendingVersion==e.version&&e.desired&&e.admitted&&!e.owned&&boxes[index].valid==1;
                MetricQueueAge(e,false);CancelHide(index,true);queueVisits++;
                if(valid&&ValidatePendingGeometry(index)){ApplyHide(index);if(e.owned)hideAttempts++;}else Metrics?.Add(RuntimeMetrics.Counter.HideInvalidDequeued);
            }
            if(behindQueuedCount>0&&!opticLive)ApplyBehindHides();
            StepDisabledLodCatchup();
            ApplyDisabledLods();
        }
        void Hide(int index)
        {
            var e=entries[index];var r=e.renderer;
            if(e.owned||r==null||!r.enabled||r.forceRenderingOff||!(e.gameObject??r.gameObject).activeInHierarchy)return;
            e.oldForce=false;e.oldShadow=r.shadowCastingMode;
            if(PreserveEntryShadows(e)&&e.oldShadow!=ShadowCastingMode.Off&&e.oldShadow!=ShadowCastingMode.ShadowsOnly)
            {e.appliedShadow=ShadowCastingMode.ShadowsOnly;r.shadowCastingMode=e.appliedShadow;}
            // PC details that nothing else re-enables hide with PC's own mechanism (enabled=false leaves Unity's cull scene);
            // everything else (loot, panes, movables, ShadowsOnly-preserved details) keeps forceRenderingOff/ShadowsOnly.
            else if(e.pc&&pc!=null&&pc.CanDisable(r)){e.appliedShadow=e.oldShadow;r.enabled=false;e.disabledHide=true;}
            else{e.appliedShadow=e.oldShadow;r.forceRenderingOff=true;}
            StateWrites++;e.owned=true;SyncHeldBit(index);deltaCache?.SetOwned(index,true);e.ownedIndex=owned.Count;owned.Add(index);Suppressed[e.kind]++;HideTransitions++;
            DisabledLodOwned(index,true);
            auditStudy?.Change(e,5);
            Metrics?.Add(RuntimeMetrics.Counter.HideApplied);MetricQueueAge(e,true);
            ShadowOwnershipChanged(e,true);
            SyncAuditLane(index);
        }
        string Stale(Slot slot,Camera current)
        {
            SourceTranslation=Vector3.Distance(slot.position,current.transform.position);
            SourceRotation=Quaternion.Angle(slot.rotation,current.transform.rotation);
            SourceProjectionDelta=0;var p=current.projectionMatrix;
            for(int i=0;i<16;i++)if(i!=8&&i!=9)SourceProjectionDelta=Math.Max(SourceProjectionDelta,Math.Abs(p[i]-slot.projection[i]));
            if(slot.generation!=generation)return "generation";
            if(current.pixelWidth!=width||current.pixelHeight!=height||current.cullingMask!=mask||current.orthographic)return "camera layout";
            if(Time.frameCount-slot.frame>EffectiveMaxAge)return "age";
            if(SourceTranslation>host.MotionDistance.Value)return "translation/cut";
            if(SourceRotation>host.MotionAngle.Value)return "rotation/cut";
            for(int i=0;i<16;i++)if(i!=8&&i!=9&&Math.Abs(p[i]-slot.projection[i])>1e-4)return "projection";
            if(Math.Abs(p.m02-slot.projection.m02)>8f/width||Math.Abs(p.m12-slot.projection.m12)>8f/height)return "projection jitter";
            return "";
        }
        Slot retained;
        static double MillisecondsSince(long start)=>(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;
        int NativeJitterPhases;
        bool RefreshConfirmationPolicy(int phases,int cycle,int required)
        {
            // Only a different set of native jitter positions invalidates proof. EFT doubles the
            // per-position repeat count while an optic is live: same positions, longer cycle, so the
            // stricter requirement applies to new admissions without restoring existing ownership.
            bool positions=confirmationObserved&&phases!=NativeJitterPhases;
            bool changed=positions||confirmationObserved&&(cycle!=NativeJitterCycleFrames||required!=EffectiveConfirmationQueries);
            if(changed&&host.EngineLive&&DiagnosticAvailable)
                ReportDiagnostic("RefreshConfirmationPolicy "+(positions?"restore":"retain")+": phases="+NativeJitterPhases+"->"+phases+" cycle="+NativeJitterCycleFrames+"->"+cycle+" required="+EffectiveConfirmationQueries+"->"+required+" owned="+owned.Count);
            NativeJitterPhases=phases;NativeJitterCycleFrames=cycle;EffectiveConfirmationQueries=required;confirmationObserved=true;
            if(!positions)return true;
            RestoreAllMeasured();ApplyMs=RestoreMs;DiscardPendingResults();Rejection="jitter confirmation changed";return false;
        }
        internal void SyncDepthMapping()
        {
            if(!disposed)
            {
                double now=Time.realtimeSinceStartupAsDouble;
                pc.CheckRetainedCamera(camera);pc.UpdateRetainedDetails(now);
                pc.CheckLightCamera(camera);pc.UpdateLightEligibility(now);
            }
            if(disposed||host.FlipDepthY.Value==depthMapping)return;
            if(host.EngineLive&&DiagnosticAvailable)ReportDiagnostic("SyncDepthMapping restore: flipY="+depthMapping+"->"+host.FlipDepthY.Value+" owned="+owned.Count);
            depthMapping=host.FlipDepthY.Value;
            RestoreAll();DiscardPendingResults();
            Rejection="depth Y mapping changed; awaiting fresh result";
        }
        void OtherCamera(Camera c)
        {
            if(PrepareOpticCamera(c))return;
            var metrics=Metrics;long inclusiveStart=metrics?.Begin()??0;metrics?.Add(RuntimeMetrics.Counter.OtherCameraCalls);
            OtherCallbacks++;
            if(lastOtherCamera!=c){lastOtherCamera=c;OtherCameraName=c.name;}
            // Record other-camera restoration separately. An unrelated callback
            // must never overwrite the gameplay consumer's measured duration.
            if(c.cameraType!=CameraType.Game){metrics?.Add(RuntimeMetrics.Counter.OtherNonGame);if(metrics!=null)metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs,inclusiveStart);return;}
            if(owned.Count==0){metrics?.Add(RuntimeMetrics.Counter.OtherNoOwned);if(metrics!=null)metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs,inclusiveStart);return;}
            if((c.cullingMask&eligibleLayerMask)==0){metrics?.Add(RuntimeMetrics.Counter.OtherMaskExcluded);if(metrics!=null)metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs,inclusiveStart);return;}
            long start=Stopwatch.GetTimestamp();int count=owned.Count;
            if(!ReferenceEquals(diagnosticRestoringCamera,c)&&DiagnosticAvailable)
            {
                diagnosticRestoringCamera=c;
                ReportOtherCameraRestore(c,count);
            }
            try{RestoreAll();OtherRestorations++;OtherRestoredRenderers+=count;}
            catch(Exception ex){Fail(ex);}
            finally{OtherRestoreMs=MillisecondsSince(start);OverlayOtherMs+=OtherRestoreMs;if(metrics!=null){metrics.Duration(RuntimeMetrics.Counter.OtherRestoreMs,OtherRestoreMs);metrics.Add(RuntimeMetrics.Counter.OtherRestoreCalls);metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs,inclusiveStart);}}
        }
        static bool IncrementalPoseReason(string reason)=>reason=="translation/cut"||reason=="rotation/cut"||reason=="projection"||reason=="projection jitter"||reason=="age";
        int expiryFrame=-1;
        internal long StaleExpiryRestores;
        // Allocated on first expiry; reflection-built engines skip field initializers.
        List<int> expiredRequeue;
        // Staged cadences already deliver results (interval-1) frames older than EveryFrame.
        internal int EffectiveMaxAge=>host.MaxAge.Value+Math.Max(1,queryInterval)-1;
        void ExpireHeldVisibility()
        {
            if(expiryFrame==Time.frameCount)return;expiryFrame=Time.frameCount;
            long start=Stopwatch.GetTimestamp();
            int count=Math.Min(owned.Count,host.HideBudget?.Value??256);
            if(count>0&&expiredRequeue==null)expiredRequeue=new List<int>(count);
            for(int i=0;i<count;i++){int index=owned[owned.Count-1];bool behind=entries[index].behindHide;Restore(index);expiredRequeue.Add(index);StaleExpiryRestores++;if(behind){BehindRequeue(index);if(!entries[index].behindQueued)BehindHandBack(index);}}
            double elapsed=MillisecondsSince(start);RestoreMs+=elapsed;
            Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs,elapsed);Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
        }
        void ConsumeRetained(string reason)
        {
            ClearConsumerPhases();DecodeMs=ApplyMs=0;
            holdNewOcclusion=reason!="";
            if(diagnosticStaleReason!=reason)
            {
                diagnosticStaleReason=reason;
                if(holdNewOcclusion&&!IncrementalPoseReason(reason)&&host.EngineLive&&DiagnosticAvailable)
                    ReportDiagnostic("Stale restore: reason="+reason+" SourceTranslation="+SourceTranslation+" SourceRotation="+SourceRotation+" SourceProjectionDelta="+SourceProjectionDelta+
                        " pixels current="+camera.pixelWidth+"x"+camera.pixelHeight+" slot="+retained.diagnosticWidth+"x"+retained.diagnosticHeight+
                        " mask current=0x"+camera.cullingMask.ToString("X8")+" slot=0x"+retained.diagnosticMask.ToString("X8")+" generation="+generation+"/"+retained.generation+" owned="+owned.Count);
            }
            if(holdNewOcclusion&&!IncrementalPoseReason(reason))
            {
                if(lastConsumed!=retained.token){Rejected++;lastConsumed=retained.token;ObserveSnapshotSlice(false);}
                Rejection=reason;RestoreAllMeasured();ApplyMs=RestoreMs;reconfirmDesired=true;return;
            }
            if(reason=="age")ExpireHeldVisibility();
            Rejection=reason==""?"none":reason;
            bool opticHold=OpticHoldActive&&!retained.opticMerged;
            holdNewOcclusion|=opticHold;
            if(opticHold){OpticHoldConsumes++;Metrics?.Add(RuntimeMetrics.Counter.OpticHoldConsumes);}
            if(lastConsumed==retained.token&&applied)
            {
                PumpSuppression(EffectiveDebugVisible);
                DecodeMs=ConfirmationMs;ApplyMs=RestoreMs+HideApplyMs;return;
            }
            if(lastConsumed!=retained.token)
            {
                if(holdNewOcclusion){Rejected++;if(reason!="")IncrementalPoseResults++;}else Accepted++;
                lastConsumed=retained.token;
            }
            // An older moving-camera sample may reveal geometry, but cannot
            // admit or apply a new hide. Existing suppression, packed states,
            // queues and proof history survive normal walking and turning.
            double priorRestore=RestoreMs;
            ValidateCoverageResult(retained);TraceFrameBegin(retained);ConsumeData(retained.data,EffectiveDebugVisible);
            RestoreMs+=priorRestore;ApplyMs+=priorRestore;
            applied=true;
        }
        void ConsumeData(uint[] data,bool debugVisible)
        {
            Metrics?.ObserveFrame(Time.frameCount);
            long beforeHides=HideTransitions,beforeRestores=RestoreTransitions;
            long start=Stopwatch.GetTimestamp();
            ClearConsumerPhases();
            if(classificationInvalid)ResetClassification();
            SyncBehindSetting(debugVisible);
            EnsureClassificationCache();
            bool freshSample=retained==null||admissionToken!=retained.token;
            validConfirmationSample=freshSample&&!holdNewOcclusion;
            bool completedObservation=freshSample&&ObserveSnapshotSlice(validConfirmationSample);
            // The optic renders with its own TAA through the same postprocessing statics; keep the
            // FPS camera's confirmation policy while it is live instead of adopting optic values.
            if(!opticLive)EffectiveConfirmationQueries=Math.Max(1,host.RequiredConfirmation);
            ConfirmationVisits=0;
            if(reconfirmDesired)
            {
                // A rejected pose breaks the temporal proof, not registry
                // membership. Reconfirm only previously occluded candidates;
                // leave packed state/frustum counts and visible lanes intact.
                foreach(int index in desired)
                {var e=entries[index];RemoveWaiting(index);e.admitted=false;e.occludedSamples=0;AddWaiting(index);}
                reconfirmDesired=false;
            }
            // Tokens identify accepted samples; gaps never count as additional evidence.
            if(freshSample)admissionToken=retained==null?-1:retained.token;
            PrepareTinyHoleStability(debugVisible);
            DecodeSetupMs=MillisecondsSince(start);long phaseStart=Stopwatch.GetTimestamp();
            UpdateVisibilityCache(data);
            CopyFrustumCounts();PackedScanMs=MillisecondsSince(phaseStart);
            ChangedRenderers=deltaCache.RawChangedCount;ActionableRenderers=0;ScannedWords=deltaCache.ScannedWords;DecodedWords=deltaCache.ExaminedWords;ExternalRetries=0;
            int count=0;
            phaseStart=Stopwatch.GetTimestamp();
            // Detailed reasons are observed only during an explicitly armed trace.
            if(trace!=null)for(int i=0;i<entries.Count;i++)
                if(boxes[i].valid==1&&TryPacketRaw(retained,i,out int traceRaw))TraceClassification(i,(byte)traceRaw);
            DiagnosticDecodeMs=MillisecondsSince(phaseStart);phaseStart=Stopwatch.GetTimestamp();
            PcFollowBeginConsume(debugVisible);
            for(int change=0;change<deltaCache.ChangedCount;change++)
            {
                int i=deltaCache.ChangedIndices[change];
                if(i>=entries.Count||boxes[i].valid!=1)continue;
                ActionableRenderers++;
                var e=entries[i];byte state=deltaCache.CurrentStates[change];
                e.lastState=state;
                if(e.pcFollow&&!debugVisible)PcFollowTransition(i,e,state);
                bool behindFar=false,revealBehind=false;
                if(behindActive)
                {
                    bool behindHold=state==3&&deltaCache.IsBehindHold(i);
                    behindFar=behindHold&&deltaCache.IsBehindFar(i);
                    if(e.behindHide){if(state==1)ConvertBehindHide(i,e);else revealBehind=!behindHold;}
                }
                if(state==1)
                {
                    AddDesired(i);
                    if(e.owned){e.admitted=true;RemoveWaiting(i);}
                    else if(!e.admitted)AddWaiting(i);
                    else QueueHide(i);
                }
                else if(state==3&&e.owned&&!revealBehind)
                {
                    // A forced metadata revisit must preserve the same held
                    // ownership invariant as a filtered outside transition.
                    // A behind hide stays out of desired/admitted/held state: it has no occlusion proof.
                    if(!e.behindHide){AddDesired(i);e.admitted=true;RemoveWaiting(i);CancelHide(i);RemoveRetry(i);}
                }
                else
                {
                    if(e.pending)CancelHide(i);if(e.desired)RemoveDesired(i);if(e.retry)RemoveRetry(i);if(e.waiting)RemoveWaiting(i);e.occludedSamples=0;e.admitted=false;
                    // Leaving the query frustum is not evidence of visibility.
                    // Keep an existing hide until a visible/uncertain result;
                    // cancel future hides and admission for offscreen candidates.
                    // A behind hide is the exception: it reveals as soon as its lane is no longer behind.
                    if(e.owned&&(state!=3||revealBehind))applyQueue[count++]=-i-1;
                }
                if(behindActive)BehindObserve(i,e,state,behindFar,data);
                SyncAuditLane(i);
            }
            ClassificationMs=MillisecondsSince(phaseStart);
            var metrics=Metrics;if(metrics!=null){metrics.Duration(RuntimeMetrics.Counter.SetupMs,DecodeSetupMs);metrics.Duration(RuntimeMetrics.Counter.ScanMs,PackedScanMs);metrics.Duration(RuntimeMetrics.Counter.ClassificationMs,ClassificationMs);metrics.Duration(RuntimeMetrics.Counter.DiagnosticDecodeMs,DiagnosticDecodeMs);metrics.Add(RuntimeMetrics.Counter.CanonicalForcedOrChanged,ChangedRenderers);metrics.Add(RuntimeMetrics.Counter.ActionableChanges,ActionableRenderers);}
            metrics?.Add(RuntimeMetrics.Counter.SetupCalls);metrics?.Add(RuntimeMetrics.Counter.ScanCalls);metrics?.Add(RuntimeMetrics.Counter.ClassificationCalls);metrics?.Add(RuntimeMetrics.Counter.DiagnosticDecodeCalls);
            if(completedObservation){confirmationClock++;ObserveConfirmationPhase();}
            DrainTimedConfirmations();
            DecodeMs=MillisecondsSince(start);start=Stopwatch.GetTimestamp();
            metrics?.Duration(RuntimeMetrics.Counter.DecodeMs,DecodeMs);metrics?.Add(RuntimeMetrics.Counter.DecodeCalls);
            for(int i=0;i<count;i++){int restored=-applyQueue[i]-1;Restore(restored);if(!debugVisible)PcFollowAfterRestore(restored);}
            RestoreMs=MillisecondsSince(start);
            Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs,RestoreMs);
            Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
            ApplyTimedSuppression(debugVisible);
            ApplyMs=MillisecondsSince(start);
            LastNewHides=(int)(HideTransitions-beforeHides);LastNewRestores=(int)(RestoreTransitions-beforeRestores);
            ApplyOperations=LastNewHides+LastNewRestores;
        }
        void PreCull(Camera c)
        {
            if(disposed||invalid)return;
            long start=Stopwatch.GetTimestamp();
            var metrics=Metrics;metrics?.CameraVisit(c,c==camera?0:1,owned.Count);
            long beforeHides=HideTransitions,beforeRestores=RestoreTransitions;
            if(c==camera)RefreshCoverage();
            if(invalid){if(c==camera&&metrics!=null){metrics.Add(RuntimeMetrics.Counter.ConsumeCoverageInvalid);metrics.Elapsed(RuntimeMetrics.Counter.ConsumeMs,start);metrics.Add(RuntimeMetrics.Counter.ConsumeCalls);}return;}
            if(Frozen)
            {
                if(c==camera)metrics?.Add(RuntimeMetrics.Counter.ConsumeFrozen);
                if(c==camera)ClearConsumerPhases();
                if(c==camera)
                {LastNewHides=(int)(HideTransitions-beforeHides);LastNewRestores=(int)(RestoreTransitions-beforeRestores);ApplyOperations=LastNewHides+LastNewRestores;ConsumeMs=dynamicEntries!=null&&dynamicEntries.Count>0?MillisecondsSince(start):0;OverlayConsumeMs+=ConsumeMs;if(metrics!=null){metrics.Elapsed(RuntimeMetrics.Counter.ConsumeMs,start);metrics.Add(RuntimeMetrics.Counter.ConsumeCalls);}}
                return;
            }
            // Early exit before starting the gameplay timer. The previous code
            // reached its finally block with a stale shared preparation stopwatch.
            if(c!=camera){OtherCamera(c);return;}
            ObserveOpticLive();
            GameplayCallbacks++;
            ClearConsumerPhases();
            DecodeMs=ApplyMs=0;ApplyOperations=ChangedRenderers=DecodedWords=ExternalRetries=ExternalDisabledChecks=ConfirmationVisits=0;
            try
            {
                // Unrelated cameras see restored geometry; supported optics use
                // the merged query and never trigger this restore/reapply path.
                if(!host.EngineLive||!host.SuppressionMode)
                {
                    if(!diagnosticInactive&&host.EngineLive&&DiagnosticAvailable)
                        ReportDiagnostic("ConsumeInactive restore: EngineLive="+host.EngineLive+" SuppressionMode="+host.SuppressionMode+" owned="+owned.Count);
                    diagnosticInactive=true;
                    metrics?.Add(RuntimeMetrics.Counter.ConsumeInactive);RestoreAllMeasured();ApplyMs=RestoreMs;return;
                }
                diagnosticInactive=false;
                SyncDecalPolicy();SyncBehindSetting(EffectiveDebugVisible);
                // SSAA changes the shared native cycle for TAA/DLSS/FSR and render scale.
                // A new jitter position set restarts proof; a repeat-count change does not.
                // While the optic (own TAA, shared statics) is live the FPS policy is held.
                if(!opticLive&&!RefreshConfirmationPolicy(host.NativeJitterPhases,host.NativeJitterCycleFrames,host.RequiredConfirmation))return;
                SyncQueryCadence();
                if(stagedPath)SelectRangePacket();
                else
                {
                Slot newest=null;
                int floor=Math.Max(lastConsumed,retained==null?-1:retained.token);
                foreach(var s in slots)if(s!=retained&&s.ready)
                {
                    if(s.generation!=generation||s.token<=floor){metrics?.Add(RuntimeMetrics.Counter.ReadyRejected);s.ready=false;continue;}
                    if(newest==null||s.token>newest.token)newest=s;
                }
                if(newest!=null)
                {
                    if(retained!=null)retained.ready=false;
                    retained=newest;
                    foreach(var s in slots)if(s!=retained&&s.ready){metrics?.Add(RuntimeMetrics.Counter.ReadySuperseded);s.ready=false;}
                }
                }
                if(retained==null){metrics?.Add(RuntimeMetrics.Counter.ConsumeAwaitingResult);holdNewOcclusion=true;Rejection="awaiting result; visibility retained";return;}
                ResultAge=Time.frameCount-retained.frame;string reason=Stale(retained,c);
                metrics?.Add(RuntimeMetrics.Counter.ConsumedSourceAgeFrames,ResultAge);metrics?.Add(RuntimeMetrics.Counter.ConsumedAgeSamples);
                if(metrics!=null){if(retained.metricReadSession==metrics.Id){metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeFrames,Time.frameCount-retained.metricReadFrame);metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeSamples);}else metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeUnknown);}
                ConsumeRetained(reason);
            }
            catch(Exception ex){Fail(ex);}
            finally{ConsumeMs=MillisecondsSince(start);OverlayConsumeMs+=ConsumeMs;metrics?.Duration(RuntimeMetrics.Counter.ConsumeMs,ConsumeMs);metrics?.Add(RuntimeMetrics.Counter.ConsumeCalls);LastNewHides=(int)(HideTransitions-beforeHides);LastNewRestores=(int)(RestoreTransitions-beforeRestores);ApplyOperations=LastNewHides+LastNewRestores;}
        }
        void Read(Slot slot,AsyncGPUReadbackRequest request)
        {
            var start=Stopwatch.GetTimestamp();
            var metrics=Metrics;bool metricMain=metrics?.CallbackThread()??false;metrics?.Add(RuntimeMetrics.Counter.Completions);
            try
            {
                if(disposed||Frozen||slot.generation!=generation){metrics?.Add(RuntimeMetrics.Counter.CompletionIgnored);return;}
                if(request.hasError){metrics?.Add(RuntimeMetrics.Counter.CompletionErrors);ReadbackErrors++;Rejection="GPU readback";invalid=true;ReleaseOpticResources();RestoreAll();return;}
                var data=request.GetData<uint>();
                int count=slot.payloadWords>0?slot.payloadWords:words;
                if(data.Length!=count||data[0]!=width||data[1]!=height||data[2]!=0||data[3]!=slot.token){metrics?.Add(RuntimeMetrics.Counter.CompletionErrors);ReadbackErrors++;Rejection="GPU source metadata";invalid=true;ReleaseOpticResources();RestoreAll();return;}
                long copyStart=metrics?.Begin()??0;
                if(slot.ranged)Unity.Collections.NativeArray<uint>.Copy(data,0,slot.data,0,count);
                else data.CopyTo(slot.data);
                if(metrics!=null)
                {
                    metrics.Elapsed(RuntimeMetrics.Counter.CopyMs,copyStart);metrics.Add(RuntimeMetrics.Counter.CopyCalls);metrics.Add(RuntimeMetrics.Counter.CopyBytes,data.Length*4L);
                    if(metricMain){slot.metricReadSession=metrics.Id;slot.metricReadFrame=Time.frameCount;metrics.Add(RuntimeMetrics.Counter.CompletionSourceAgeFrames,slot.metricReadFrame-slot.frame);metrics.Add(RuntimeMetrics.Counter.CompletionAgeSamples);}
                    else metrics.Add(RuntimeMetrics.Counter.CompletionAgeUnknown);
                }
                slot.ready=true;
            }
            catch(Exception ex){Fail(ex);}
            finally{slot.busy=false;CallbackMs=(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;OverlayCallbackMs+=CallbackMs;metrics?.Duration(RuntimeMetrics.Counter.CallbackMs,CallbackMs);metrics?.Add(RuntimeMetrics.Counter.CallbackCalls);}
        }
        void Audit()
        {
            if(Time.unscaledTime<nextAudit)return;nextAudit=Time.unscaledTime+.25f;
            int begin=auditCursor,count=Math.Min(64,entries.Count-begin);
            for(int i=begin;i<begin+count;i++)
            {
                var e=entries[i];
                if(e.dynamic||e.retired)continue;
                uint value=e.renderer==null?20u:e.renderer.localToWorldMatrix!=e.matrix?22u:EligibleNow(e)?1u:0u;
                if(value==1)eligibleLayerMask|=1<<e.renderer.gameObject.layer;
                if(value==22){PromoteDynamic(i);continue;}
                if(boxes[i].valid!=value){InvalidateEntry(i);if(boxes[i].valid==1)Eligible[e.kind]--;if(value==1)Eligible[e.kind]++;boxes[i].valid=value;MarkBoundsDirty(i);}
            }
            auditCursor=(begin+count)%entries.Count;
        }
        void PreRender(Camera c)
        {
            var metrics=Metrics;
            if(c!=null&&c==opticCamera){try{CaptureOpticView();}catch(Exception ex){Fail(ex);}return;}
            if(c!=camera){metrics?.Add(RuntimeMetrics.Counter.PrepareWrongCamera);return;}
            if(disposed){metrics?.Add(RuntimeMetrics.Counter.PrepareDisposed);return;}
            if(invalid){metrics?.Add(RuntimeMetrics.Counter.PrepareInvalid);return;}
            if(Frozen){metrics?.Add(RuntimeMetrics.Counter.PrepareFrozen);return;}
            if(!host.EngineLive){metrics?.Add(RuntimeMetrics.Counter.PrepareRaidInactive);return;}
            if(!host.SuppressionMode){metrics?.Add(RuntimeMetrics.Counter.PrepareModeInactive);return;}
            if(lastQuery==Time.frameCount){metrics?.Add(RuntimeMetrics.Counter.PrepareDuplicateFrame);return;}
            watch.Restart();Slot slot=null;
            metrics?.CameraVisit(c,2,owned.Count);
            try
            {
                if(c.pixelWidth!=width||c.pixelHeight!=height||c.cullingMask!=mask||detailMode>0&&DetailDisplaySize()!=detailOutputSize)
                {
                    if(DiagnosticAvailable)
                    {
                        var display=detailMode>0?DetailDisplaySize():detailOutputSize;
                        ReportDiagnostic("PreRender camera layout restore:"+
                            (c.pixelWidth!=width?" pixelWidth="+width+"->"+c.pixelWidth:"")+
                            (c.pixelHeight!=height?" pixelHeight="+height+"->"+c.pixelHeight:"")+
                            (c.cullingMask!=mask?" cullingMask=0x"+mask.ToString("X8")+"->0x"+c.cullingMask.ToString("X8"):"")+
                            (detailMode>0&&display!=detailOutputSize?" DetailDisplaySize="+detailOutputSize+"->"+display:"")+" owned="+owned.Count);
                    }
                    invalid=true;Rejection="camera layout";ReleaseOpticResources();RestoreAll();return;
                }
                SyncDecalPolicy();
                SyncQueryCadence();
                if(!snapshotActive&&!QueryDue()){CadenceSkipped++;renderCommands?.Clear();PrepareMs=0;return;}
                lastQuery=Time.frameCount;RefreshOwnedCoverage();if(invalid)return;Audit();FlushBounds();timing?.Drain();
                foreach(var s in slots)if(!s.busy&&!s.ready){slot=s;break;}
                if(slot==null){BusyDrops++;renderCommands?.Clear();return;}
                PrepareQuerySlot(slot);
                slot.diagnosticWidth=width;slot.diagnosticHeight=height;slot.diagnosticMask=mask;
                Record(slot);slot.busy=true;
                Submitted++;
                metrics?.Add(RuntimeMetrics.Counter.Submissions);
                SubmittedSnapshot(slot);
            }
            catch(Exception ex){renderCommands?.Clear();if(slot!=null){slot.busy=false;slot.ready=false;}Fail(ex);}
            finally{PrepareMs=watch.Elapsed.TotalMilliseconds;OverlayPrepareMs+=PrepareMs;metrics?.Duration(RuntimeMetrics.Counter.PrepareMs,PrepareMs);metrics?.Add(RuntimeMetrics.Counter.PrepareCalls);}
        }
        void Record(Slot slot)
        {RecordQueryCommands(slot,new RenderTargetIdentifier(BuiltinRenderTextureType.ResolvedDepth));}
        void RecordQueryCommands(Slot slot,RenderTargetIdentifier sourceDepth)
        {
            var cb=renderCommands;cb.Clear();
            if(timing!=null){Marshal.WriteInt32(slot.packet,slot.token);cb.IssuePluginEventAndData(timing.Callback,0,slot.packet);}
            cb.SetComputeIntParam(shader,reversedId,SystemInfo.usesReversedZBuffer?1:0);cb.SetComputeIntParam(shader,sourceTokenId,slot.sourceCycleToken);
            cb.SetComputeIntParam(shader,resultTokenId,slot.token);
            // One bind covers the level-0 copy (CopyDepth/CopyDepthSnapshot), later ranged slices without a snapshot block, and the query kernel's FullDepth reads.
            BindNearIgnore(cb,slot,false);
            bool buildSnapshot=!slot.ranged||slot.sliceIndex==0;
            int level0Kernel=slot.ranged&&detailMode>=2?snapshotCopyKernel:copyKernel,kernel=slot.ranged?rangeQueryKernel:queryKernel;
            // The mask is drawn before the level-0 copy and read by it, by the query's full-depth refinements and (N2-N4) by the retained snapshot; later ranged slices read the already-masked snapshot.
            BindActorMask(cb,buildSnapshot,level0Kernel,kernel);
            if(buildSnapshot)
            {
            Metrics?.Add(RuntimeMetrics.Counter.SnapshotBuilds);
            cb.BeginSample("FuckThisCulling.HiZ");
            for(int i=0;i<levels.Count;i++)
            {
                int k=i==0?level0Kernel:reduceKernel;var dst=levels[i];
                sourceSize[0]=i==0?width:levels[i-1].width;sourceSize[1]=i==0?height:levels[i-1].height;destSize[0]=dst.width;destSize[1]=dst.height;
                cb.SetComputeIntParams(shader,sourceSizeId,sourceSize);cb.SetComputeIntParams(shader,destinationSizeId,destSize);cb.SetComputeIntParam(shader,recordSourceId,i==0?1:0);
                if(i==0&&slot.ranged&&detailMode>=2)cb.SetComputeTextureParam(shader,k,snapshotDepthId,snapshotDepth);
                cb.SetComputeBufferParam(shader,k,depthInfoId,info);cb.SetComputeTextureParam(shader,k,sourceId,i==0?sourceDepth:new RenderTargetIdentifier(levels[i-1]));cb.SetComputeTextureParam(shader,k,destinationId,dst);cb.DispatchCompute(shader,k,(dst.width+7)/8,(dst.height+7)/8,1);
            }
            cb.EndSample("FuckThisCulling.HiZ");
            }
            if(timing!=null)cb.IssuePluginEventAndData(timing.Callback,1,slot.packet);
            cb.BeginSample("FuckThisCulling.Query");fullSize[0]=width;fullSize[1]=height;cb.SetComputeIntParams(shader,fullSizeId,fullSize);
            cb.SetComputeIntParam(shader,boxCountId,slot.sourceBoxCount);cb.SetComputeIntParam(shader,levelCountId,levels.Count);cb.SetComputeIntParam(shader,topOriginId,slot.flipY?1:0);
            cb.SetComputeMatrixParam(shader,vpId,slot.sourceQueryVP);cb.SetComputeVectorParam(shader,cameraPositionId,slot.position);cb.SetComputeFloatParam(shader,nearPlaneId,slot.sourceNear);cb.SetComputeFloatParam(shader,depthBiasId,slot.sourceBias);
            cb.SetComputeFloatParam(shader,depthBiasMaxMetresId,depthBiasMaxMetres);cb.SetComputeVectorParam(shader,depthProjectionId,slot.sourceDepthProjection);
            cb.SetComputeMatrixParam(shader,rasterVpId,slot.sourceRasterVP);
            if(slot.ranged){cb.SetComputeIntParam(shader,rangeFirstId,slot.firstWord);cb.SetComputeIntParam(shader,rangeCountId,slot.wordCount);cb.SetComputeIntParam(shader,rangeStrideId,slot.groupStride);}
            cb.SetComputeIntParam(shader,detailModeId,detailMode);cb.SetComputeVectorParam(shader,detailOutputSizeId,new Vector4(detailOutputSize.x,detailOutputSize.y,0,0));
            cb.SetComputeFloatParam(shader,detailMinDistanceId,detailDistance);cb.SetComputeFloatParam(shader,detailMaxDiameterId,detailDiameter);cb.SetComputeFloatParam(shader,detailMaxVisibleAreaId,detailVisibleArea);
            cb.SetComputeFloatParam(shader,detailBoundsScaleId,boxScale);cb.SetComputeFloatParam(shader,detailBoundsPaddingId,boxPadding);cb.SetComputeFloatParam(shader,detailStaticBoundsPaddingId,staticBoxPadding);
            BindDecalPolicy(cb,false);BindNearZone(cb,slot,false);BindBehind(cb,slot,false);
            cb.SetComputeTextureParam(shader,kernel,fullDepthId,slot.ranged&&detailMode>=2?new RenderTargetIdentifier(snapshotDepth):sourceDepth);
            cb.SetComputeFloatParam(shader,smallCullDistanceId,smallDistanceEnabled?smallDistance:0);
            cb.SetComputeBufferParam(shader,kernel,boxesId,bounds);cb.SetComputeBufferParam(shader,kernel,depthInfoId,info);cb.SetComputeBufferParam(shader,kernel,compactId,slot.buffer);
            BindBoxAxes(cb,kernel);
            for(int i=0;i<13;i++)cb.SetComputeTextureParam(shader,kernel,hizIds[i],levels[Math.Min(i,levels.Count-1)]);
            FlushHeldMask(cb);cb.SetComputeBufferParam(shader,kernel,heldMaskId,heldMask);
            // TestCompact/TestCompactRange run one box per thread (four adjacent threads build one packed word); MergeOptic* keep one thread per packed word.
            int packedWords=slot.ranged?slot.wordCount:(slot.sourceBoxCount+3)/4;
            cb.DispatchCompute(shader,kernel,(packedWords*4+63)/64,1,1);
            int groups=(packedWords+63)/64;RecordOpticMerge(slot,groups);
            if(gpuChanges)
            {
                int mark=slot.ranged?rangeChangeKernel:changeKernel;
                cb.SetComputeIntParam(shader,packedWordCountId,slot.wordCount);cb.SetComputeIntParam(shader,dirtyMaskOffsetId,4+slot.wordCount);
                cb.SetComputeBufferParam(shader,mark,compactId,slot.buffer);cb.SetComputeBufferParam(shader,mark,previousVisibilityId,previousVisibility);
                cb.DispatchCompute(shader,mark,(slot.wordCount+31)/32,1,1);
            }
            cb.EndSample("FuckThisCulling.Query");
            if(timing!=null)cb.IssuePluginEventAndData(timing.Callback,2,slot.packet);
            cb.RequestAsyncReadback(slot.buffer,slot.payloadWords*4,0,slot.callback);
        }
        void PostRender(Camera c){if(!disposed&&!invalid&&c==camera&&!Frozen){Metrics?.CameraVisit(c,3,owned.Count);renderCommands?.Clear();}}
        void Fail(Exception ex){invalid=true;Rejection="failure";ReleaseOpticResources();RestoreAll();host.Report("HiZ failed open: "+ex);}
        public void Dispose()
        {
            EndAuditPopulation("engine-disposed");
            if(disposed)return;disposed=true;
            ReleaseAllDisabledLods();
            if(committed||!preparing)RestoreAll();
            UnbindPcDetailHooks();
            coverageLifecycle?.Dispose();coverageLifecycle=null;
            if(committed||!preparing)
            {
                Camera.onPreCull-=PreCull;Camera.onPreRender-=PreRender;Camera.onPostRender-=PostRender;
                if(renderCommands!=null&&camera!=null)camera.RemoveCommandBuffer(CameraEvent.BeforeReflections,renderCommands);
            }
            renderCommands?.Clear();
            if(opticCommands!=null&&opticCamera!=null)opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections,opticCommands);
            // Only mode/scene teardown blocks; no steady-state waits or readbacks of images.
            if(slots.Any(s=>s!=null&&s.busy))AsyncGPUReadback.WaitAllRequests();
            ReleaseOpticResources();opticCamera=null;opticManager=null;
            renderCommands?.Release();renderCommands=null;
            timing?.Dispose();timing=null;
            foreach(var slot in slots)if(slot!=null)
            {
                slot.buffer?.Release();slot.buffer=null;
                if(slot.packet!=IntPtr.Zero){Marshal.FreeHGlobal(slot.packet);slot.packet=IntPtr.Zero;}
            }
            bounds?.Release();bounds=null;info?.Release();info=null;
            axesBounds?.Release();axesBounds=null;
            heldMask?.Release();heldMask=null;heldBits=null;heldDirtyMin=int.MaxValue;heldDirtyMax=-1;
            previousVisibility?.Release();previousVisibility=null;
            if(snapshotDepth!=null){snapshotDepth.Release();UnityEngine.Object.Destroy(snapshotDepth);snapshotDepth=null;}
            ReleaseActorMask();
            foreach(var rt in levels){rt.Release();UnityEngine.Object.Destroy(rt);}levels.Clear();
        }
    }
}
