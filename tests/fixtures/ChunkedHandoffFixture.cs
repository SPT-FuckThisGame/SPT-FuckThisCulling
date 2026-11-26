// Unity Editor bridge method body. CPU-only post-PauseDrain handoff cursor checks.
// Edit mode deliberately avoids native CullingManager registration. Native light eligibility,
// replacement/identity draining, lamp policy and restore ordering remain covered by PcLightHandoffFixture.
// No camera rendering, GPU allocation/dispatch, scene stepping, or global native job draining.
if(EditorApplication.isPlaying)throw new Exception("Chunked handoff CPU fixture requires edit mode.");
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var gt=a.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
var lt=a.GetType("FuckThisCulling.Engine.CoverageLifecycle",true);
void Drain(System.Collections.IEnumerator work)
{
    int count=0;try{while(work.MoveNext())if(++count>10000)throw new Exception("Handoff cursor did not terminate");}
    finally{(work as IDisposable)?.Dispose();}
}
var layout=Activator.CreateInstance(a.GetType("FuckThisCulling.PerfectCulling.PcLayout",true),true);
var worker=((FieldInfo)KitGet(layout,"Threads")).DeclaringType;var switcher=((FieldInfo)KitGet(layout,"SwitcherRenderers")).DeclaringType;
bool originalWorker=(bool)KitStatic(worker,"disableWorkThread"),originalSwitchers=(bool)KitStatic(switcher,"AllowRuntimeUpdate");
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Chunked handoff fixture: "+why);}
var objects=new List<GameObject>();var pending=new List<object>();
var bakeGroups=new Dictionary<object,object>();
GameObject Node(string name){var go=new GameObject("HiZ chunked handoff "+name);objects.Add(go);return go;}
MeshRenderer Cube(string name,Transform parent=null)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name="HiZ chunked handoff "+name;objects.Add(go);
    if(parent!=null)go.transform.SetParent(parent,false);go.transform.position+=new Vector3(30000,10000,0);return go.GetComponent<MeshRenderer>();
}
var ownerObject=Node("loot owner");ownerObject.SetActive(false);var owner=ownerObject.AddComponent<EFT.Interactive.LootItem>();ownerObject.SetActive(true);
var details=new[]{Cube("hidden loot",ownerObject.transform),Cube("hidden detail"),Cube("visible detail"),Cube("forced detail"),Cube("independent candidate")};
var sharedShadow=Cube("shared PC shadow");sharedShadow.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
var hiddenShadow=Cube("exclusively hidden PC shadow");hiddenShadow.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
var proxy=Cube("PC proxy");var writer=Node("saved writer").AddComponent<Light>();
var renderers=details.Concat(new[]{sharedShadow,hiddenShadow,proxy}).ToArray();
var originals=new Dictionary<MeshRenderer,(bool,bool,UnityEngine.Rendering.ShadowCastingMode)>();
for(int i=0;i<renderers.Length;i++)
{
    var r=renderers[i];r.enabled=i!=0&&i!=1;r.forceRenderingOff=i==3;
    originals.Add(r,(r.enabled,r.forceRenderingOff,r.shadowCastingMode));
}
var originalPositions=details.ToDictionary(r=>r,r=>r.transform.position);
void ResetFlags()
{
    foreach(var pair in originals){pair.Key.enabled=pair.Value.Item1;pair.Key.forceRenderingOff=pair.Value.Item2;pair.Key.shadowCastingMode=pair.Value.Item3;}
    foreach(var pair in originalPositions)pair.Key.transform.position=pair.Value;
    writer.enabled=true;
}
object Group(object gate,MeshRenderer[] members,bool exclusive=false)
{
    var group=Activator.CreateInstance(gt.GetNestedType("ShadowLodGroup",BindingFlags.NonPublic),true);
    foreach(var r in members)((HashSet<Renderer>)KitGet(group,"_details")).Add(r);
    if(exclusive)((HashSet<Renderer>)KitGet(group,"_shadows")).Add(hiddenShadow);
    ((HashSet<Renderer>)KitGet(group,"_shadows")).Add(sharedShadow);((System.Collections.IList)KitGet(gate,"ShadowGroups")).Add(group);return group;
}
object Setup(bool keepShadows)
{
    ResetFlags();var gate=Activator.CreateInstance(gt,true);
    KitSet(gate,"_preparedLayout",layout);KitSet(gate,"_preparedGeneration",KitStatic(gt,"TopologyGeneration"));
    foreach(var r in details.Take(4)){((HashSet<Renderer>)KitGet(gate,"_details")).Add(r);((HashSet<Renderer>)KitGet(gate,"Owned")).Add(r);}
    ((HashSet<Renderer>)KitGet(gate,"Proxies")).Add(proxy);((HashSet<Renderer>)KitGet(gate,"ShadowLods")).Add(sharedShadow);
    ((HashSet<Renderer>)KitGet(gate,"ShadowLods")).Add(hiddenShadow);
    Group(gate,new[]{details[0],details[1]},true);Group(gate,new[]{details[2],details[3]});
    var groups=(System.Collections.IList)KitGet(gate,"_preparedGroups");
    var bake=Activator.CreateInstance(groups.GetType().GetGenericArguments()[0],true);KitSet(bake,"isGroupEnabled",true);groups.Add(bake);
    var snapshot=Activator.CreateInstance(gt.GetNestedType("Snapshot",BindingFlags.NonPublic),true);
    KitSet(snapshot,"_workerDisabled",originalWorker);KitSet(snapshot,"_switchersAllowed",originalSwitchers);
    ((System.Collections.IDictionary)KitGet(snapshot,"_writers")).Add(writer,true);KitSet(gate,"_snapshot",snapshot);
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the handoff path reads to the former fallbacks.
    var settings=KitSettings(a,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("PreservedShadowRadius",keepShadows?1e9f:0f),("PreservedShadowMinDiameter",0f),("BoundsScale",1f),("BoundsPadding",0f),("StaticBoundsPadding",-1f),("DisableHiddenLodGroups",false));
    var engine=KitEngine(a,32,settings,KitHost(a,null,0),gate);
    // The kit's engine is registered with the PC detail hooks bound; this fixture's engine stayed unregistered and unhooked until the manual registration below.
    KitUnbindGateObserver(engine);KitSet(KitRegistry(engine),"_open",false);KitSet(engine,"_preparing",true);KitCall(KitDisabledLods(engine),"BeginShadowTopology");
    foreach(var r in details)KitCallAny(engine,"AddCandidate",r,r.GetComponent<MeshFilter>(),r.sharedMaterials);
    // The registry's opening step indexes each staged slot by renderer and, for dynamic ones, tracks it and binds its owners.
    var registry=KitRegistry(engine);
    for(int index=0;index<(int)KitGet(registry,"Count");index++)KitCall(registry,"IndexStaged",index);
    KitCall(registry,"Open");KitCall(KitShadows(engine),"CaptureShadowPolicy",KitGet(KitHostOf(engine),"Mode"),(bool)KitGet(engine,"_preparing"));Drain((System.Collections.IEnumerator)KitCallAny(engine,"PrepareShadowLods"));
    // This router deliberately bypasses Harmony installation, not instance field
    // initialization. Match the real lifecycle's constructor-owned collections.
    var router=KitEmpty(lt);KitSet(router,"_changedOwners",new HashSet<Component>());KitSet(router,"_changedRenderers",new HashSet<MeshRenderer>());
    KitSet(router,"_retiringOwners",new HashSet<Component>());KitSet(router,"_journalStack",new List<Transform>());
    KitCallAny(engine,"BeginPreparedHandoff",router);
    KitSet(router,"_nextMutationReport",double.PositiveInfinity);
    // The preparation is built through its production constructor on the engine's own fixture host; its raid/assets/timeline are kit parts the handoff path never calls.
    var p=KitPreparation(a,KitHostOf(engine),settings,gate);KitSet(p,"_hooks",router);KitSet(p,"_staged",engine);KitSet(p,"<IsHandoff>k__BackingField",true);
    KitSet(p,"_handoffWork",KitCall(p,"HandoffSteps",true));pending.Add(p);
    bakeGroups.Add(p,bake);
    // Inject only the atomic post-drain ownership state; no real PC job/camera writer is touched.
    writer.enabled=false;KitSet(worker,"disableWorkThread",true);KitSet(switcher,"AllowRuntimeUpdate",false);
    return p;
}
string[] State(object p)
{
    var engine=KitGet(p,"_staged");var result=new List<string>();
    foreach(var r in renderers)result.Add(r.enabled+"/"+r.forceRenderingOff+"/"+r.shadowCastingMode);
    for(int i=0;i<(int)KitGet(KitRegistry(engine),"Count");i++)result.Add("entry:"+KitOwned(engine,i)+"/"+KitRetired(engine,i)+"/"+KitKind(engine,i)+"/"+KitCall(KitRegistry(engine),"RawBounds",i));
    result.Add("Eligible:"+string.Join(",",KitEligible(engine)));result.Add("Suppressed:"+string.Join(",",KitSuppressed(engine)));
    foreach(var state in (System.Collections.IEnumerable)KitGet(KitShadows(engine),"_preparedStates"))result.Add("shadow:"+KitGet(state,"drawGroups")+"/"+KitGet(state,"suppressed"));
    result.Add("native:"+KitStatic(worker,"disableWorkThread")+"/"+KitStatic(switcher,"AllowRuntimeUpdate")+"/"+writer.enabled);
    return result.ToArray();
}
// The lifecycle's handoff reconciler keeps the per-slot handoff flags (HandoffReconciler._handoff, a struct array); the flag is read from a boxed copy of the slot's record.
bool HandoffDirty(object engine,int slot)=>(bool)KitGet(((Array)KitGet(KitLifecycle(engine),"_reconciler._handoff")).GetValue(slot),"dirty");
void Restored(object p,string why)
{
    var bake=bakeGroups[p];
    KitCall(p,"Cancel");
    foreach(var pair in originals)Check(pair.Key.enabled==pair.Value.Item1&&pair.Key.forceRenderingOff==pair.Value.Item2&&pair.Key.shadowCastingMode==pair.Value.Item3,why+" exact renderer "+pair.Key.name);
    Check((bool)KitStatic(worker,"disableWorkThread")==originalWorker&&(bool)KitStatic(switcher,"AllowRuntimeUpdate")==originalSwitchers&&writer.enabled,why+" exact globals/writer");
    Check(!(bool)KitGet(KitGet(p,"_gate"),"IsOff"),why+" gate released");
    Check((bool)KitGet(bake,"isGroupEnabled"),why+" exact saved group flag");
}
try
{
    foreach(bool keepShadows in new[]{false,true})
    {
        var single=Setup(keepShadows);Drain((System.Collections.IEnumerator)KitGet(single,"_handoffWork"));var expected=State(single);
        Check((int)KitGet(single,"_gate._snapshot.Groups.Count")==1,"group baseline cursor captured native group before writes");
        Restored(single,"single-frame");
        var tiny=Setup(keepShadows);var work=(System.Collections.IEnumerator)KitGet(tiny,"_handoffWork");int cursors=0;var phases=new HashSet<string>();
        while(work.MoveNext()){cursors++;phases.Add((string)KitGet(tiny,"Phase"));Check(!writer.enabled,"writer remains paused at every cursor");}
        Check(cursors>details.Length*2,"one-item slices span many frames");Check(State(tiny).SequenceEqual(expected),"tiny-budget/single-frame renderer/ownership/shadow/global parity");
        Check(phases.Contains("Snapshot")&&phases.Contains("ReconcileSeed")&&phases.Contains("ShadowFinalize"),"all nonempty CPU phases yield");Restored(tiny,"tiny-budget");
        for(int stop=0;stop<=cursors;stop++)
        {
            var p=Setup(keepShadows);var cursor=(System.Collections.IEnumerator)KitGet(p,"_handoffWork");for(int step=0;step<stop;step++)if(!cursor.MoveNext())break;
            var engine=KitGet(p,"_staged");Restored(p,"cancel cursor "+stop);Check(KitOwnedCount(engine)==0,"cancel releases every seeded owner");
        }
    }
    {
        var p=Setup(false);var work=(System.Collections.IEnumerator)KitGet(p,"_handoffWork");var engine=KitGet(p,"_staged");
        int limit=0;while(!KitOwned(engine,0)){Check(work.MoveNext(),"loot reaches seeded ownership");if(++limit>1000)throw new Exception("Seed cursor stalled");}
        var router=KitGet(p,"_hooks");KitCall(router,"Before",owner,false);
        Check(!KitOwned(engine,0)&&details[0].enabled&&!details[0].forceRenderingOff,"owner prefix restores seeded flags synchronously");
        details[0].transform.position+=new Vector3(10,0,0);KitCall(router,"After",owner,false);
        Check(!(bool)KitGet(engine,"_invalid"),"world-loot hooks route normally rather than restoring through the fail-open handler");
        Check((int)KitGet(router,"MutationGeneration")>0&&((HashSet<Component>)KitGet(router,"_changedOwners")).Contains(owner),"handoff router journals while routing invalidation");
        Drain(work);Check(!KitOwned(engine,0)&&!HandoffDirty(engine,0),"mutated seed is revalidated and not reacquired");
        Check(((Bounds)KitCall(KitRegistry(engine),"RawBounds",0)).center==details[0].bounds.center,"mutation revalidation refreshes bounds before commit");Restored(p,"owner mutation");
    }
    {
        var p=Setup(true);var work=(System.Collections.IEnumerator)KitGet(p,"_handoffWork");var engine=KitGet(p,"_staged");var router=KitGet(p,"_hooks");
        var retained=KitRegistry(engine);int retainedCount=(int)KitGet(retained,"Count");
        int generation=(int)KitStatic(gt,"TopologyGeneration");
        var spawned=Node("late loot during handoff");spawned.SetActive(false);
        var lateOwner=spawned.AddComponent<EFT.Interactive.LootItem>();spawned.AddComponent<Light>();var culling=spawned.AddComponent<CullingLightObject>();
        var late=Cube("late handoff loot detail",spawned.transform);spawned.SetActive(true);
        KitCall(router,"After",lateOwner,true);
        int cursors=0;
        while(work.MoveNext())
        {
            KitCall(router,"Before",owner,false);details[0].transform.position+=Vector3.right;KitCall(router,"After",owner,false);
            KitCall(gt,"RecordTopologyMutation",culling,"Start");
            if(cursors%16==0&&cursors<128)
            {
                var botGear=Node("continuous pooled bot-like loot "+cursors);botGear.SetActive(false);
                var gearOwner=botGear.AddComponent<EFT.Interactive.LootItem>();botGear.AddComponent<Light>();var gearCull=botGear.AddComponent<CullingLightObject>();
                Cube("pooled gear detail",botGear.transform);KitCall(router,"After",gearOwner,true);
                KitCall(gt,"RecordTopologyMutation",gearCull,"Start");
                KitCall(router,"Before",gearOwner,true);Object.DestroyImmediate(botGear);
            }
            Check(!(bool)KitGet(p,"Cancelled")&&ReferenceEquals(retained,KitRegistry(engine))&&(int)KitGet(retained,"Count")>=retainedCount,"handoff churn never discards registration");
            if(++cursors>10000)throw new Exception("Churn prevented finite handoff completion");
        }
        Check((int)KitStatic(gt,"TopologyGeneration")==generation,"non-map light/culling churn leaves bake topology valid");
        int lateSlot=KitSlotOf(engine,late);
        Check(lateSlot>=0,"late loot discovered during handoff");
        Check(Object.Equals(KitCall(KitRegistry(engine),"Loot",lateSlot),lateOwner)&&((Bounds)KitCall(KitRegistry(engine),"RawBounds",lateSlot)).center==late.bounds.center,"late entry matches fresh owner/bounds registration");
        Check((int)KitGet(KitRegistry(engine),"OwnerQueueCount")>0,"final concurrent mutations transfer to active owner queue without requiring quiescence");
        Restored(p,"absorbed handoff churn");
        Check(late.enabled&&!late.forceRenderingOff,"late handoff candidate exact restore");
    }
    string result="CHUNKED_HANDOFF_CPU_PASS checks="+checks+"; identical single-frame/one-cursor-per-frame CPU snapshot/seed/shared-shadow final states, cancellation at every CPU cursor, synchronous owner-prefix restore plus finite journal/revalidation, continuous owner/late-loot/non-map PC-light churn without registration restart, active-queue transfer, exact renderer/shadow/group/global/writer restore. Native-light eligibility/worker behavior remains covered separately by PcLightHandoffFixture. No live visual/GPU/performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/chunked-handoff-cpu.txt",result);return result;
}
finally
{
    foreach(var p in pending)KitCall(p,"Cancel");
    KitSet(worker,"disableWorkThread",originalWorker);KitSet(switcher,"AllowRuntimeUpdate",originalSwitchers);
    foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);
}
