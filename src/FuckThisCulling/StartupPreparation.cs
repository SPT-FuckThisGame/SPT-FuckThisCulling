using System;
using System.Collections.Generic;
using System.Collections;
using System.Diagnostics;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        struct AncestorContext
        {
            internal LootItem loot;internal WorldInteractiveObject interactive;internal WindowBreaker window;
            internal Rigidbody body;internal Animator animator;internal Animation animation;internal bool blocked;
            internal void Visit(Transform t)
            {
                // GetComponent includes disabled components and inactive GameObjects. Taking
                // self first is exactly the nearest-owner rule of GetComponentInParent(true).
                loot=t.GetComponent<LootItem>()??loot;interactive=t.GetComponent<WorldInteractiveObject>()??interactive;
                window=t.GetComponent<WindowBreaker>()??window;body=t.GetComponent<Rigidbody>()??body;
                animator=t.GetComponent<Animator>()??animator;animation=t.GetComponent<Animation>()??animation;
                blocked|=t.GetComponent<EFT.Player>()!=null;
            }
            internal static AncestorContext Above(Transform t)
            {
                if(t==null)return default;
                return new AncestorContext{loot=t.GetComponentInParent<LootItem>(true),interactive=t.GetComponentInParent<WorldInteractiveObject>(true),window=t.GetComponentInParent<WindowBreaker>(true),body=t.GetComponentInParent<Rigidbody>(true),animator=t.GetComponentInParent<Animator>(true),animation=t.GetComponentInParent<Animation>(true),blocked=t.GetComponentInParent<EFT.Player>(true)!=null};
            }
        }
        static bool ValidMaterials(Material[] materials)
        {
            if(materials.Length==0)return false;
            for(int i=0;i<materials.Length;i++)if(materials[i]==null||materials[i].shader==null)return false;
            return true;
        }
        static byte MaterialKind(Material[] materials,out bool decal)
        {
            bool glass=materials.Length>0,tree=false;decal=materials.Length>0;
            for(int i=0;i<materials.Length;i++)
            {
                var m=materials[i];var shader=m==null?null:m.shader;string name=shader==null?null:shader.name;
                if(name!=null&&name.Contains("SpeedTree"))tree=true;
                if(name==null||!name.StartsWith("Decal/",StringComparison.Ordinal))decal=false;
                if(!Glass(m))glass=false;
            }
            return (byte)(tree?1:glass?2:0);
        }
        static void ReadOwners(Entry e)
        {
            var r=e.renderer;e.loot=r.GetComponentInParent<LootItem>(true);e.interactive=r.GetComponentInParent<WorldInteractiveObject>(true);e.window=r.GetComponentInParent<WindowBreaker>(true);
            e.body=r.GetComponentInParent<Rigidbody>(true);e.animator=r.GetComponentInParent<Animator>(true);e.animation=r.GetComponentInParent<Animation>(true);
        }
        static void ClassifyOwners(Entry e)
        {
            e.dynamic=e.loot!=null||e.interactive!=null||e.window!=null||e.body!=null||e.animator!=null||e.animation!=null;
            e.unsupportedRecoveryDriver=HasUnsupportedDriver(e);
            if(e.window!=null)e.kind=2;
            SetAnchor(e);
        }
        static Entry CandidateMetadata(MeshRenderer renderer,MeshFilter filter,Material[] materials,AncestorContext owners)
        {
            bool sky=false;
            for(int i=0;i<materials.Length;i++)if(materials[i].shader.name.StartsWith("Time of Day/",StringComparison.Ordinal)){sky=true;break;}
            var t=renderer.transform;byte kind=MaterialKind(materials,out bool decal);
            var e=new Entry{renderer=renderer,filter=filter,mesh=filter.sharedMesh,parent=t.parent,transform=t,gameObject=renderer.gameObject,rendererId=renderer.GetInstanceID(),matrix=renderer.localToWorldMatrix,rawBounds=renderer.bounds,localBounds=renderer.localBounds,staticBatched=renderer.isPartOfStaticBatch,preparedMetadata=true,kind=kind,decal=decal,sky=sky,loot=owners.loot,interactive=owners.interactive,window=owners.window,body=owners.body,animator=owners.animator,animation=owners.animation};
            ClassifyOwners(e);return e;
        }
        static bool DestroyedOwner(Component owner)=>!ReferenceEquals(owner,null)&&owner==null;
        static bool NeedsOwnerRevalidation(Entry e)=>e.transform.parent!=e.parent||e.anchor==null||e.anchor.parent!=e.anchorParent||DestroyedOwner(e.loot)||DestroyedOwner(e.interactive)||DestroyedOwner(e.window)||DestroyedOwner(e.body)||DestroyedOwner(e.animator)||DestroyedOwner(e.animation);

        // Main-thread preparation never changes renderer flags or global PC gates.
        // Unity discovery calls and individual Harmony/GPU operations are indivisible;
        // traversal, topology processing, entries and installation yield between items.
        internal sealed class StartupPreparation
        {
            struct Frame { internal Transform transform;internal AncestorContext owners;internal int child;internal bool visited; }
            readonly List<Frame> stack=new List<Frame>();
            readonly Queue<Scene> scenes=new Queue<Scene>();readonly HashSet<int> sceneHandles=new HashSet<int>();
            readonly List<GameObject> roots=new List<GameObject>();int rootIndex;
            readonly List<Entry> candidates=new List<Entry>();readonly List<MeshRenderer> shadows=new List<MeshRenderer>();
            readonly Dictionary<MeshRenderer,Entry> seen=new Dictionary<MeshRenderer,Entry>();
            Plugin host;PcGeometryGate gate;CoverageLifecycle hooks;VisibilityEngine staged;
            IEnumerator runtimeWork,lootWork;bool runtimeDone,lootScanned;int ownerGeneration;
            IEnumerator handoffWork;bool handoffReady;
            internal bool IsHandoff { get; private set; }
            internal int HandoffFrames { get; private set; }
            internal int HandoffCandidateCount { get; private set; }
            internal double HandoffCpuMs { get; private set; }
            internal double HandoffMaxFrameMs { get; private set; }
            readonly Dictionary<string,double> handoffTimes=new Dictionary<string,double>();
            internal string HandoffTotals
            {
                get
                {
                    var text=new System.Text.StringBuilder();
                    foreach(string step in new[]{"PauseDrain","GateTopology","GPU","Snapshot","Lights","ReconcileSeed","ShadowTopology","ShadowFinalize","Commit"})
                    { if(text.Length>0)text.Append(", ");text.Append(step).Append('=').Append(HandoffMs(step).ToString("F1")); }
                    return text.ToString();
                }
            }
            double HandoffMs(string step)=>handoffTimes.TryGetValue(step,out double value)?value:0d;
            sealed class PhaseTiming
            {
                internal string Name;internal double Started,Ended,CpuMs;internal int Frames,LastFrame=-1;
            }
            readonly List<PhaseTiming> phaseTimeline=new List<PhaseTiming>();
            PhaseTiming currentTiming;string currentPhase="Map";long phaseCpuStart;
            internal string Phase
            {
                get=>currentPhase;
                private set
                {
                    if(currentPhase==value&&currentTiming!=null)return;
                    double now=Time.realtimeSinceStartupAsDouble;
                    FinishPhase(now);currentPhase=value;
                    if(IsHandoff)return;
                    currentTiming=new PhaseTiming{Name=value,Started=now,Ended=now};
                    phaseTimeline.Add(currentTiming);CountPhaseFrame();
                }
            }
            void CountPhaseFrame()
            {
                if(currentTiming!=null&&currentTiming.LastFrame!=Frames)
                { currentTiming.LastFrame=Frames;currentTiming.Frames++; }
            }
            void AccountPhaseCpu()
            {
                long now=Stopwatch.GetTimestamp();
                if(phaseCpuStart!=0&&currentTiming!=null)
                {
                    double elapsed=(now-phaseCpuStart)*1000d/Stopwatch.Frequency;
                    currentTiming.CpuMs+=elapsed;
                    phaseTimes.TryGetValue(currentTiming.Name,out double previous);phaseTimes[currentTiming.Name]=previous+elapsed;
                }
                if(phaseCpuStart!=0)phaseCpuStart=now;
            }
            void FinishPhase(double now)
            {
                AccountPhaseCpu();
                if(currentTiming!=null){currentTiming.Ended=now;currentTiming=null;}
            }
            internal string PhaseTimeline
            {
                get
                {
                    var text=new System.Text.StringBuilder();
                    foreach(var item in phaseTimeline)
                    {
                        if(text.Length>0)text.Append(", ");
                        double end=ReferenceEquals(item,currentTiming)?Time.realtimeSinceStartupAsDouble:item.Ended;
                        text.Append(item.Name).Append('=').Append(Plugin.StartupNumber(end-item.Started)).Append(" s/")
                            .Append(Plugin.StartupNumber(item.CpuMs)).Append(" ms/").Append(item.Frames).Append('f');
                    }
                    return text.ToString();
                }
            }
            readonly Dictionary<string,double> phaseTimes=new Dictionary<string,double>();
            readonly Dictionary<string,double> reportedPhaseTimes=new Dictionary<string,double>();
            internal string TakeStepPhaseTotals()
            {
                var text=new System.Text.StringBuilder();
                foreach(var item in phaseTimes)
                {
                    reportedPhaseTimes.TryGetValue(item.Key,out double previous);
                    double delta=item.Value-previous;reportedPhaseTimes[item.Key]=item.Value;
                    if(delta<=0)continue;
                    if(text.Length>0)text.Append(", ");
                    text.Append(item.Key).Append('=').Append(Plugin.StartupNumber(delta));
                }
                return text.ToString();
            }
            internal string PhaseTotals
            {
                get
                {
                    var text=new System.Text.StringBuilder();
                    foreach(var item in phaseTimes){if(text.Length>0)text.Append(", ");text.Append(item.Key).Append('=').Append(item.Value.ToString("F1"));}
                    return text.ToString();
                }
            }
            readonly Dictionary<string,StepCostHistogram> stepCosts=new Dictionary<string,StepCostHistogram>();
            readonly List<string> stepCostOrder=new List<string>();
            internal string StepCostSummary
            {
                get
                {
                    var text=new System.Text.StringBuilder();
                    foreach(string phase in stepCostOrder)
                    {
                        var cost=stepCosts[phase];if(text.Length>0)text.Append("; ");
                        text.Append(phase).Append("=n:").Append(cost.Count).Append(" total:").Append(cost.TotalMs.ToString("F1"))
                            .Append(" p50:").Append(cost.PercentileMs(.5d).ToString("F3")).Append(" p95:").Append(cost.PercentileMs(.95d).ToString("F3"))
                            .Append(" p99:").Append(cost.PercentileMs(.99d).ToString("F3")).Append(" max:").Append(cost.MaxMs.ToString("F3"));
                    }
                    return text.ToString();
                }
            }
            internal StartupPreparation() { }
            internal void ObserveMutations()=>ReportMutations();
            internal StartupPreparation(Plugin plugin,PcGeometryGate geometry) { host=plugin;gate=geometry; }
            bool MapComplete=>stack.Count==0&&scenes.Count==0&&rootIndex>=roots.Count;
            internal double TotalMs { get; private set; }
            internal int Frames { get; private set; }
            internal int Count=>candidates.Count;
            internal bool OwnersDirty=>hooks!=null&&ownerGeneration!=hooks.MutationGeneration;
            internal bool Complete=>!IsHandoff&&(host==null?MapComplete&&lootWork==null:
                runtimeDone&&MapComplete&&gate.TopologyValid&&staged!=null&&staged.PreparationCameraAvailable&&
                (!host.TryPreparationCamera(out var current)||staged.PreparedCameraMatches(current)));
            internal bool Cancelled { get; private set; }
            internal static bool LocationScene(Scene scene)=>scene.isLoaded&&scene.path.Replace('\\','/').IndexOf("/Locations/",StringComparison.OrdinalIgnoreCase)>=0;
            internal void AddScene(Scene scene)
            {
                if(!Cancelled&&LocationScene(scene)&&sceneHandles.Add(scene.handle))scenes.Enqueue(scene);
            }
            internal void AddRoot(Transform root,bool blocked)
            {
                if(Cancelled||root==null)return;
                var owners=AncestorContext.Above(root.parent);owners.blocked|=blocked;
                if(owners.blocked||root.GetComponent<EFT.Player>()!=null)return;
                stack.Add(new Frame{transform=root,owners=owners});
            }
            internal void Advance(double milliseconds)
            {
                if(Cancelled||IsHandoff)return;
                ReportMutations();
                if(host!=null&&runtimeDone&&!Complete)
                { runtimeDone=false;runtimeWork=RefreshSteps(); }
                if(Complete)return;
                long start=Stopwatch.GetTimestamp();Frames++;
                phaseCpuStart=start;
                if(currentTiming!=null)CountPhaseFrame();
                else if(host==null)Phase=currentPhase;
                do
                {
                    // Phase transitions split CPU accounting even when a cursor crosses several phases.
                    long stepStart;
                    if(host==null)
                    {
                        if(lootWork!=null){stepStart=Stopwatch.GetTimestamp();AdvanceLootStep();}
                        else{stepStart=Stopwatch.GetTimestamp();Step();}
                    }
                    else
                    {
                        if(runtimeWork==null)runtimeWork=RuntimeSteps();
                        stepStart=Stopwatch.GetTimestamp();if(!runtimeWork.MoveNext())runtimeDone=true;
                    }
                    double stepMs=(Stopwatch.GetTimestamp()-stepStart)*1000d/Stopwatch.Frequency;
                    if(!stepCosts.TryGetValue(Phase,out var cost))
                    { cost=new StepCostHistogram();stepCosts.Add(Phase,cost);stepCostOrder.Add(Phase); }
                    cost.Add(stepMs);
                    AccountPhaseCpu();
                    if(Phase=="WaitLoot"||Phase=="WaitCamera")break;
                    if(runtimeDone)break;
                } while(!Complete&&(Stopwatch.GetTimestamp()-start)*1000d/Stopwatch.Frequency<milliseconds);
                TotalMs+=(Stopwatch.GetTimestamp()-start)*1000d/Stopwatch.Frequency;
                phaseCpuStart=0;
                if(Complete)FinishPhase(Time.realtimeSinceStartupAsDouble);
            }
            void ReportMutations()
            {
                hooks?.ReportMutations(host);
            }
            IEnumerator RefreshSteps()
            {
                if(!gate.TopologyValid)
                {
                    host?.LogStartupPhaseRestart("map bake topology",PcGeometryGate.TopologyMutationSource,"GateTopology, ShadowTopology",Phase,TotalMs);
                    Phase="GateTopology";
                    do { foreach(var ignored in Slices(gate.PrepareTopology()))yield return null; }while(!gate.TopologyValid);
                    if(staged!=null)
                    {
                        Phase="ShadowTopology";
                        foreach(var ignored in Slices(staged.RefreshPcMembershipSteps()))yield return null;
                    }
                }
                if(staged!=null&&host!=null&&host.TryPreparationCamera(out var current)&&!staged.PreparedCameraMatches(current))
                {
                    host.LogStartupPhaseRestart(staged.PreparedCameraObjectMatches(current)?"gameplay camera layout":"gameplay camera replacement",
                        CoverageLifecycle.Describe(current),"GPU",Phase,TotalMs);
                    Phase="GPU";
                    foreach(var ignored in Slices(staged.RefreshPreparedCameraSteps(current)))yield return null;
                }
                Phase="Ready";
            }

            IEnumerator RuntimeSteps()
            {
                Phase="Hooks";
                if(hooks==null)hooks=CoverageLifecycle.Prepare();
                while(hooks.InstallStep())yield return null;
                ownerGeneration=hooks.MutationGeneration;
                Phase="GateTopology";
                while(!gate.TopologyValid)
                {
                    var topology=gate.PrepareTopology();
                    try { while(topology.MoveNext())yield return null; }
                    finally { (topology as IDisposable)?.Dispose(); }
                }
                Phase="Map";
                while(!MapComplete){Step();yield return null;}
                Phase="WaitLoot";yield return null; // Blocking step A ends even if loot is already available.
                while(!host.LootPreparationReady)yield return null;
                Phase="Loot";
                BeginLootPass(true);
                while(lootWork!=null){AdvanceLootStep();yield return null;}
                Phase="Owners";
                var owners=RevalidateOwners();
                while(owners.MoveNext())yield return null;
                Phase="WaitCamera";
                Camera gameplay;
                while(!host.TryPreparationCamera(out gameplay))yield return null;
                Phase="Bundle";
                var compute=host.PrepareShader();yield return null;
                staged=new VisibilityEngine(host,gameplay,compute,gate,true);
                var build=staged.PrepareRuntime(this);
                try { while(build.MoveNext())yield return null; }
                finally { (build as IDisposable)?.Dispose(); }
                yield return null; // Account the final GPU allocation step before publishing timings.
                staged.DiscoveryMs=PhaseMs("Ambient")+PhaseMs("Candidates");
                staged.CoverageInitMs=PhaseMs("Coverage");staged.BoundsInitMs=PhaseMs("Storage");
                staged.ShadowInitMs=PhaseMs("ShadowTopology");staged.AuditInitMs=PhaseMs("Audit");staged.GpuInitMs=PhaseMs("GPU");
                staged.RegistrationMs=staged.DiscoveryMs+staged.CoverageInitMs+staged.BoundsInitMs+staged.ShadowInitMs+staged.AuditInitMs+staged.GpuInitMs;
                foreach(var ignored in Slices(RefreshSteps()))yield return null;
                Phase="Ready";
            }
            double PhaseMs(string phase)=>phaseTimes.TryGetValue(phase,out double elapsed)?elapsed:0d;
            internal IEnumerator RevalidateOwners()
            {
                ownerGeneration=hooks.MutationGeneration;
                var changed=new List<Component>(hooks.ChangedOwners);
                var dirty=new HashSet<MeshRenderer>(hooks.ChangedRenderers);
                hooks.ChangedOwners.Clear();hooks.ChangedRenderers.Clear();
                foreach(var owner in changed)
                {
                    if(PcGeometryGate.SceneObject(owner)&&!hooks.Retiring(owner)&&!CoverageLifecycle.PlayerOwner(owner))
                    {
                        AddRoot(owner.transform,false);
                        while(!MapComplete){Step();yield return null;}
                    }
                    yield return null;
                }
                // Capture descendants before destruction/reparenting; only affected
                // entries need expensive component/material/native bounds reads.
                foreach(var renderer in dirty)
                {
                    if(renderer!=null&&!CoverageLifecycle.PlayerOwner(renderer)&&seen.TryGetValue(renderer,out var e)&&e!=null&&e.filter!=null)
                    {
                        ReadOwners(e);e.kind=MaterialKind(renderer.sharedMaterials,out e.decal);ClassifyOwners(e);
                        e.parent=e.transform.parent;e.mesh=e.filter.sharedMesh;
                        CaptureBounds(e);hooks.RevalidatedEntries++;
                    }
                    yield return null;
                }
            }
            internal bool BeginLootPass(bool spawned)
            {
                if(Cancelled||!spawned||lootScanned||lootWork!=null)return false;
                lootWork=LootSteps();return true;
            }
            void AdvanceLootStep()
            {
                Phase="Loot";
                if(lootWork.MoveNext())return;
                (lootWork as IDisposable)?.Dispose();lootWork=null;lootScanned=true;
            }
            IEnumerator LootSteps()
            {
                var loot=Resources.FindObjectsOfTypeAll<LootItem>();yield return null;
                foreach(var owner in loot)
                {
                    if(PcGeometryGate.SceneObject(owner)&&owner.gameObject.activeInHierarchy&&owner.GetComponentInParent<EFT.Player>(true)==null)
                    {
                        AddRoot(owner.transform,false);
                        while(!MapComplete){Step();yield return null;}
                    }
                    yield return null;
                }
            }
            internal void SetPhase(string phase) { Phase=phase; }
            internal IEnumerator ConsumeSteps(VisibilityEngine engine)
            {
                foreach(var e in candidates)
                {
                    if(e.renderer!=null&&e.filter!=null&&e.mesh!=null&&e.renderer.GetComponentInParent<EFT.Player>(true)==null)
                        engine.AddPreparedCandidate(ResetStagingMembership(e));
                    yield return null;
                }
                foreach(var shadow in shadows)
                { if(shadow!=null)engine.CollectSiblingShadowProxy(shadow);yield return null; }
            }
            internal void BeginHandoff()
            {
                if(!Complete||staged==null)throw new InvalidOperationException("Prepared engine is not ready");
                HandoffCandidateCount=Count;IsHandoff=true;HandoffFrames=1;
                long start=Stopwatch.GetTimestamp();
                try
                {
                    Phase="PauseDrain";
                    staged.BeginPreparedHandoff(hooks);
                    gate.BeginHandoff();
                    handoffWork=HandoffSteps(true);
                }
                catch { Cancel();throw; }
                finally { AccountHandoffFrame(start,"PauseDrain"); }
            }
            void AccountHandoffFrame(long start,string atomic=null)
            {
                double elapsed=(Stopwatch.GetTimestamp()-start)*1000d/Stopwatch.Frequency;
                HandoffCpuMs+=elapsed;HandoffMaxFrameMs=Math.Max(HandoffMaxFrameMs,elapsed);
                if(atomic!=null)handoffTimes[atomic]=HandoffMs(atomic)+elapsed;
            }
            bool HandoffValid=>staged!=null;
            internal VisibilityEngine AdvanceHandoff(double milliseconds)
            {
                if(!IsHandoff||Cancelled)return null;
                long start=Stopwatch.GetTimestamp();HandoffFrames++;
                string atomic=null;
                try
                {
                    if(!HandoffValid)throw new InvalidOperationException("Prepared engine missing during handoff");
                    if(!staged.PreparationCameraAvailable&&!host.TryPreparationCamera(out _)){Phase="WaitCamera";return null;}
                    if(staged.Invalid)throw new InvalidOperationException("Hi-Z handoff hook failed");
                    if(handoffReady&&(!gate.TopologyValid||host.TryPreparationCamera(out var refreshed)&&!staged.PreparedCameraMatches(refreshed)))
                    { handoffReady=false;handoffWork=HandoffSteps(true); }
                    if(handoffReady)
                    {
                        atomic="Commit";Phase=atomic;
                        var result=staged;
                        result.CommitHandoff(hooks);
                        staged=null;hooks=null;IsHandoff=false;
                        // Ownership and hooks have transferred. Release only preparation metadata.
                        try { Cancel(); }
                        catch { result.Dispose();throw; }
                        return result;
                    }
                    do
                    {
                        long step=Stopwatch.GetTimestamp();
                        bool more=handoffWork.MoveNext();
                        double elapsed=(Stopwatch.GetTimestamp()-step)*1000d/Stopwatch.Frequency;
                        handoffTimes[Phase]=HandoffMs(Phase)+elapsed;
                        // Topology events are journaled and refreshed by the retained cursor.
                        if(staged.Invalid)throw new InvalidOperationException("Hi-Z handoff hook failed");
                        if(!more)
                        {
                            (handoffWork as IDisposable)?.Dispose();handoffWork=null;handoffReady=true;
                            break; // Commit always owns its own Update, even with an unlimited slice.
                        }
                    }while((Stopwatch.GetTimestamp()-start)*1000d/Stopwatch.Frequency<milliseconds);
                    return null;
                }
                catch { Cancel();throw; }
                finally { AccountHandoffFrame(start,atomic); }
            }
            static IEnumerable Slices(IEnumerator work)
            {
                try { while(work.MoveNext())yield return null; }
                finally { (work as IDisposable)?.Dispose(); }
            }
            IEnumerator HandoffSteps(bool initial)
            {
                // Refresh only topology/camera-bound work; never throw away registration.
                foreach(var ignored in Slices(RefreshSteps()))yield return null;
                if(initial)
                {
                    Phase="Snapshot";
                    foreach(var ignored in Slices(gate.SnapshotSteps()))yield return null;
                    foreach(var ignored in Slices(staged.SnapshotRendererSteps()))yield return null;
                    Phase="Lights";
                    foreach(var ignored in Slices(gate.LightSteps()))yield return null;
                    Phase="ReconcileSeed";
                    gate.RefreshDesiredSeed();
                    foreach(var ignored in Slices(gate.ReconcileSteps(true)))yield return null;
                }
                Phase="ReconcileSeed";
                foreach(var ignored in Slices(staged.AbsorbPreparedMutationsSteps(hooks)))yield return null;
                foreach(var ignored in Slices(staged.ReconcileSeedSteps(!initial)))yield return null;
                // A finite final dirty snapshot absorbs mutations during a sliced fixture
                // handoff. Further mutations already revoke proof and enter the active queue.
                foreach(var ignored in Slices(staged.AbsorbPreparedMutationsSteps(hooks)))yield return null;
                foreach(var ignored in Slices(staged.ReconcileSeedSteps(true)))yield return null;
                // Only now can every final reconciled eligible entry have claimed its seed.
                if(initial)foreach(var ignored in Slices(gate.RestoreUnclaimedSteps()))yield return null;
                Phase="ShadowFinalize";
                foreach(var ignored in Slices(staged.ShadowFinalizeSteps()))yield return null;
                ReportMutations();
            }
            internal VisibilityEngine Activate()
            {
                // Retained for reflection callers; runtime advances the same cursors per Update.
                BeginHandoff();
                VisibilityEngine result;
                do { result=AdvanceHandoff(double.MaxValue); }
                while(result==null&&!Cancelled);
                if(result==null)throw new InvalidOperationException("PC topology/camera changed during handoff");
                return result;
            }
            static Entry ResetStagingMembership(Entry entry)
            {
                // A journal/camera invalidation may discard a detached engine. Its
                // managed memberships are cheap to reset; never clone 400k entries.
                entry.auditIndex=entry.fastAuditIndex=-1;entry.dynamicIndex=0;
                entry.coldRecoveryNode=null;entry.coldRecoveryWake=false;entry.coldAuditRemaining=0;
                entry.shadowGroups=null;entry.shadowPreservedSize=false;
                return entry;
            }
            void Step()
            {
                if(stack.Count==0)
                {
                    if(rootIndex<roots.Count){var root=roots[rootIndex++];if(root!=null)AddRoot(root.transform,false);return;}
                    roots.Clear();rootIndex=0;
                    if(scenes.Count>0){var scene=scenes.Dequeue();if(scene.isLoaded)scene.GetRootGameObjects(roots);}return;
                }
                int last=stack.Count-1;var frame=stack[last];var t=frame.transform;
                if(t==null){stack.RemoveAt(last);return;}
                if(!frame.visited)
                {
                    // A player blocks the entire branch, not merely its renderers.
                    // Do not visit thousands of bot weapon/ammo descendants.
                    if(frame.owners.blocked||t.GetComponent<EFT.Player>()!=null){stack.RemoveAt(last);return;}
                    frame.owners.Visit(t);frame.visited=true;stack[last]=frame;
                    var r=t.GetComponent<MeshRenderer>();
                    if(!frame.owners.blocked&&r!=null&&seen.TryAdd(r,null))
                    {
                        var filter=t.GetComponent<MeshFilter>();var materials=r.sharedMaterials;
                        if(filter!=null&&filter.sharedMesh!=null&&ValidMaterials(materials))
                        {
                            if(r.shadowCastingMode==ShadowCastingMode.ShadowsOnly)shadows.Add(r);
                            else {var entry=CandidateMetadata(r,filter,materials,frame.owners);candidates.Add(entry);seen[r]=entry;}
                        }
                    }
                    return;
                }
                if(frame.child<t.childCount)
                {
                    var child=t.GetChild(frame.child++);stack[last]=frame;
                    stack.Add(new Frame{transform=child,owners=frame.owners});
                }
                else stack.RemoveAt(last);
            }
            internal void Cancel()
            {
                FinishPhase(Time.realtimeSinceStartupAsDouble);phaseCpuStart=0;
                Cancelled=true;
                var work=runtimeWork as IDisposable;runtimeWork=null;
                var handoff=handoffWork as IDisposable;handoffWork=null;
                bool restoreGate=IsHandoff;IsHandoff=false;
                var loot=lootWork as IDisposable;lootWork=null;
                var pending=staged;staged=null;var router=hooks;hooks=null;
                try { handoff?.Dispose(); }
                finally
                {
                    try { work?.Dispose(); }
                    finally
                    {
                        try { loot?.Dispose(); }
                        finally
                        {
                            try { pending?.Dispose(); }
                            finally
                            {
                                try { router?.Dispose(); }
                                finally
                                {
                                    // Engine flags are already released. Drain native light
                                    // continuations, restore exact baselines, then resume writers.
                                    try { if(restoreGate)gate?.Restore(); }
                                    finally
                                    {
                                        try { if(gate!=null&&!gate.IsOff)gate.ForgetTopology(); }
                                        finally { stack.Clear();scenes.Clear();sceneHandles.Clear();roots.Clear();rootIndex=0;candidates.Clear();shadows.Clear();seen.Clear(); }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            internal void Consume(VisibilityEngine engine)
            {
                if(Cancelled||!Complete)throw new InvalidOperationException("Hi-Z preparation is not complete");
                foreach(var e in candidates)
                {
                    if(e.renderer==null||e.filter==null||e.filter.sharedMesh==null)continue;
                    if(NeedsOwnerRevalidation(e))
                    {
                        if(e.renderer.GetComponentInParent<EFT.Player>(true)!=null)continue;
                        ReadOwners(e);e.kind=MaterialKind(e.renderer.sharedMaterials,out e.decal);ClassifyOwners(e);
                    }
                    CaptureBounds(e);e.parent=e.transform.parent;e.mesh=e.filter.sharedMesh;
                    engine.AddPreparedCandidate(e);
                }
                foreach(var shadow in shadows)if(shadow!=null)engine.CollectSiblingShadowProxy(shadow);
                // Objects instantiated under already-walked scenes are not rediscovered.
                // As with the old one-shot map walk, late loot is handled by coverage init/hooks.
                Cancel();
            }
        }
        void ConsumePrepared(StartupPreparation preparation)=>preparation.Consume(this);
    }
}
