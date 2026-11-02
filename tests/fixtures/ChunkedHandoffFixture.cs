// Unity Editor bridge method body. CPU-only post-PauseDrain handoff cursor checks.
// Edit mode deliberately avoids native CullingManager registration. Native light eligibility,
// replacement/identity draining, lamp policy and restore ordering remain covered by PcLightHandoffFixture.
// No camera rendering, GPU allocation/dispatch, scene stepping, or global native job draining.
if(EditorApplication.isPlaying)throw new Exception("Chunked handoff CPU fixture requires edit mode.");
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=a.GetType("FuckThisCulling.Plugin",true);var gt=a.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
var pt=et.GetNestedType("StartupPreparation",BindingFlags.NonPublic);var lt=a.GetType("FuckThisCulling.Engine.CoverageLifecycle",true);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Prop(object o,string n)=>o.GetType().GetProperty(n,flags).GetValue(o);
object Call(object o,string n,params object[] args)
{
    try{return o.GetType().GetMethod(n,flags).Invoke(o,args);}
    catch(TargetInvocationException error){throw new Exception("Chunked handoff runtime method "+n+" failed",error.InnerException??error);}
}
void Config(object host,string name,object value)
{
    var field=ht.GetField(name,flags);var entry=Empty(field.FieldType);Set(entry,"_typedValue",value);field.SetValue(host,entry);
}
void Drain(System.Collections.IEnumerator work)
{
    int count=0;try{while(work.MoveNext())if(++count>10000)throw new Exception("Handoff cursor did not terminate");}
    finally{(work as IDisposable)?.Dispose();}
}
var layout=Activator.CreateInstance(gt.GetNestedType("Layout",BindingFlags.NonPublic),true);
var worker=((FieldInfo)Get(layout,"Threads")).DeclaringType;var switcher=((FieldInfo)Get(layout,"SwitcherRenderers")).DeclaringType;
object Native(Type t,string n)=>t.GetField(n,statics)?.GetValue(null)??t.GetProperty(n,statics).GetValue(null);
void NativeSet(Type t,string n,bool value)
{
    var field=t.GetField(n,statics);if(field!=null)field.SetValue(null,value);else t.GetProperty(n,statics).SetValue(null,value);
}
bool originalWorker=(bool)Native(worker,"disableWorkThread"),originalSwitchers=(bool)Native(switcher,"AllowRuntimeUpdate");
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
    foreach(var r in members)((HashSet<Renderer>)Get(group,"Details")).Add(r);
    if(exclusive)((HashSet<Renderer>)Get(group,"Shadows")).Add(hiddenShadow);
    ((HashSet<Renderer>)Get(group,"Shadows")).Add(sharedShadow);((System.Collections.IList)Get(gate,"ShadowGroups")).Add(group);return group;
}
object Setup(bool keepShadows)
{
    ResetFlags();var gate=Activator.CreateInstance(gt,true);
    Set(gate,"_preparedLayout",layout);Set(gate,"_preparedGeneration",gt.GetProperty("TopologyGeneration",statics).GetValue(null));
    foreach(var r in details.Take(4)){((HashSet<Renderer>)Get(gate,"_details")).Add(r);((HashSet<Renderer>)Get(gate,"Owned")).Add(r);}
    ((HashSet<Renderer>)Get(gate,"Proxies")).Add(proxy);((HashSet<Renderer>)Get(gate,"ShadowLods")).Add(sharedShadow);
    ((HashSet<Renderer>)Get(gate,"ShadowLods")).Add(hiddenShadow);
    Group(gate,new[]{details[0],details[1]},true);Group(gate,new[]{details[2],details[3]});
    var groups=(System.Collections.IList)Get(gate,"_preparedGroups");
    var bake=Activator.CreateInstance(groups.GetType().GetGenericArguments()[0],true);Set(bake,"isGroupEnabled",true);groups.Add(bake);
    var snapshot=Activator.CreateInstance(gt.GetNestedType("Snapshot",BindingFlags.NonPublic),true);
    Set(snapshot,"WorkerDisabled",originalWorker);Set(snapshot,"SwitchersAllowed",originalSwitchers);
    ((System.Collections.IDictionary)Get(snapshot,"Writers")).Add(writer,true);Set(gate,"_snapshot",snapshot);
    var host=Empty(ht);
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Config(host,n,true);
    Config(host,"KeepShadows",keepShadows);Config(host,"PreservedShadowMinDiameter",0f);Config(host,"BoundsScale",1f);Config(host,"BoundsPadding",0f);
    var engine=Empty(et);Set(engine,"_host",host);Set(engine,"_pc",gate);Set(engine,"_mask",-1);Set(engine,"_preparing",true);Set(engine,"_shadowTopologyPreparing",true);
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_coverageAuditEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"})
    {var field=et.GetField(n,flags);field.SetValue(engine,Activator.CreateInstance(field.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);Set(engine,"_generation",1);
    Set(engine,"_boxes",Array.CreateInstance(et.GetNestedType("Box",BindingFlags.NonPublic),32));Set(engine,"_applyQueue",new int[32]);
    Set(engine,"_slots",Array.CreateInstance(et.GetNestedType("Slot",BindingFlags.NonPublic),3));
    Set(engine,"_deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache",true),flags,null,new object[]{32},null));
    foreach(var r in details)Call(engine,"AddCandidate",r,r.GetComponent<MeshFilter>(),r.sharedMaterials);
    int index=0;
    foreach(var entry in (System.Collections.IList)Get(engine,"_entries"))
    {
        ((Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex")).Add((MeshRenderer)Get(entry,"renderer"),index);
        if((bool)Get(entry,"dynamic")){Set(entry,"dynamicIndex",((List<int>)Get(engine,"_dynamicEntries")).Count);((List<int>)Get(engine,"_dynamicEntries")).Add(index);Call(engine,"BindOwners",index);}
        index++;
    }
    Set(engine,"_registryReady",true);Call(engine,"CaptureShadowPolicy");Drain((System.Collections.IEnumerator)Call(engine,"PrepareShadowLods"));
    // This router deliberately bypasses Harmony installation, not instance field
    // initialization. Match the real lifecycle's constructor-owned collections.
    var router=Empty(lt);Set(router,"ChangedOwners",new HashSet<Component>());
    Set(router,"_retiringOwners",new HashSet<Component>());Set(router,"_journalStack",new List<Transform>());
    Call(engine,"BeginPreparedHandoff",router);
    Set(router,"NextMutationReport",double.PositiveInfinity);
    var p=Activator.CreateInstance(pt,true);Set(p,"_host",host);Set(p,"_gate",gate);Set(p,"_hooks",router);Set(p,"_staged",engine);Set(p,"<IsHandoff>k__BackingField",true);
    Set(p,"_handoffWork",Call(p,"HandoffSteps",true));pending.Add(p);
    bakeGroups.Add(p,bake);
    // Inject only the atomic post-drain ownership state; no real PC job/camera writer is touched.
    writer.enabled=false;NativeSet(worker,"disableWorkThread",true);NativeSet(switcher,"AllowRuntimeUpdate",false);
    return p;
}
string[] State(object p)
{
    var engine=Get(p,"_staged");var result=new List<string>();
    foreach(var r in renderers)result.Add(r.enabled+"/"+r.forceRenderingOff+"/"+r.shadowCastingMode);
    foreach(var entry in (System.Collections.IList)Get(engine,"_entries"))result.Add("entry:"+Get(entry,"owned")+"/"+Get(entry,"retired")+"/"+Get(entry,"kind")+"/"+Get(entry,"rawBounds"));
    foreach(string n in new[]{"Eligible","Suppressed"})result.Add(n+":"+string.Join(",",(int[])Get(engine,n)));
    foreach(var state in (System.Collections.IEnumerable)Get(engine,"_preparedShadowStates"))result.Add("shadow:"+Get(state,"drawGroups")+"/"+Get(state,"suppressed"));
    result.Add("native:"+Native(worker,"disableWorkThread")+"/"+Native(switcher,"AllowRuntimeUpdate")+"/"+writer.enabled);
    return result.ToArray();
}
void Restored(object p,string why)
{
    var bake=bakeGroups[p];
    Call(p,"Cancel");
    foreach(var pair in originals)Check(pair.Key.enabled==pair.Value.Item1&&pair.Key.forceRenderingOff==pair.Value.Item2&&pair.Key.shadowCastingMode==pair.Value.Item3,why+" exact renderer "+pair.Key.name);
    Check((bool)Native(worker,"disableWorkThread")==originalWorker&&(bool)Native(switcher,"AllowRuntimeUpdate")==originalSwitchers&&writer.enabled,why+" exact globals/writer");
    Check(!(bool)Prop(Get(p,"_gate"),"IsOff"),why+" gate released");
    Check((bool)Get(bake,"isGroupEnabled"),why+" exact saved group flag");
}
try
{
    foreach(bool keepShadows in new[]{false,true})
    {
        var single=Setup(keepShadows);Drain((System.Collections.IEnumerator)Get(single,"_handoffWork"));var expected=State(single);
        Check((int)Prop(Get(Get(Get(single,"_gate"),"_snapshot"),"Groups"),"Count")==1,"group baseline cursor captured native group before writes");
        Restored(single,"single-frame");
        var tiny=Setup(keepShadows);var work=(System.Collections.IEnumerator)Get(tiny,"_handoffWork");int cursors=0;var phases=new HashSet<string>();
        while(work.MoveNext()){cursors++;phases.Add((string)Prop(tiny,"Phase"));Check(!writer.enabled,"writer remains paused at every cursor");}
        Check(cursors>details.Length*2,"one-item slices span many frames");Check(State(tiny).SequenceEqual(expected),"tiny-budget/single-frame renderer/ownership/shadow/global parity");
        Check(phases.Contains("Snapshot")&&phases.Contains("ReconcileSeed")&&phases.Contains("ShadowFinalize"),"all nonempty CPU phases yield");Restored(tiny,"tiny-budget");
        for(int stop=0;stop<=cursors;stop++)
        {
            var p=Setup(keepShadows);var cursor=(System.Collections.IEnumerator)Get(p,"_handoffWork");for(int step=0;step<stop;step++)if(!cursor.MoveNext())break;
            var engine=Get(p,"_staged");Restored(p,"cancel cursor "+stop);Check(((List<int>)Get(engine,"_owned")).Count==0,"cancel releases every seeded owner");
        }
    }
    {
        var p=Setup(false);var work=(System.Collections.IEnumerator)Get(p,"_handoffWork");var engine=Get(p,"_staged");var entry=((System.Collections.IList)Get(engine,"_entries"))[0];
        int limit=0;while(!(bool)Get(entry,"owned")){Check(work.MoveNext(),"loot reaches seeded ownership");if(++limit>1000)throw new Exception("Seed cursor stalled");}
        var router=Get(p,"_hooks");Call(router,"Before",owner,false);
        Check(!(bool)Get(entry,"owned")&&details[0].enabled&&!details[0].forceRenderingOff,"owner prefix restores seeded flags synchronously");
        details[0].transform.position+=new Vector3(10,0,0);Call(router,"After",owner,false);
        Check(!(bool)Get(engine,"_invalid"),"world-loot hooks route normally rather than restoring through the fail-open handler");
        Check((int)Prop(router,"MutationGeneration")>0&&((HashSet<Component>)Get(router,"ChangedOwners")).Contains(owner),"handoff router journals while routing invalidation");
        Drain(work);Check(!(bool)Get(entry,"owned")&&!(bool)Get(entry,"handoffDirty"),"mutated seed is revalidated and not reacquired");
        Check(((Bounds)Get(entry,"rawBounds")).center==details[0].bounds.center,"mutation revalidation refreshes bounds before commit");Restored(p,"owner mutation");
    }
    {
        var p=Setup(true);var work=(System.Collections.IEnumerator)Get(p,"_handoffWork");var engine=Get(p,"_staged");var router=Get(p,"_hooks");
        var retained=Get(engine,"_entries");
        int generation=(int)gt.GetProperty("TopologyGeneration",statics).GetValue(null);
        var spawned=Node("late loot during handoff");spawned.SetActive(false);
        var lateOwner=spawned.AddComponent<EFT.Interactive.LootItem>();spawned.AddComponent<Light>();var culling=spawned.AddComponent<CullingLightObject>();
        var late=Cube("late handoff loot detail",spawned.transform);spawned.SetActive(true);
        Call(router,"After",lateOwner,true);
        int cursors=0;
        while(work.MoveNext())
        {
            Call(router,"Before",owner,false);details[0].transform.position+=Vector3.right;Call(router,"After",owner,false);
            gt.GetMethod("RecordTopologyMutation",statics).Invoke(null,new object[]{culling,"Start"});
            if(cursors%16==0&&cursors<128)
            {
                var botGear=Node("continuous pooled bot-like loot "+cursors);botGear.SetActive(false);
                var gearOwner=botGear.AddComponent<EFT.Interactive.LootItem>();botGear.AddComponent<Light>();var gearCull=botGear.AddComponent<CullingLightObject>();
                Cube("pooled gear detail",botGear.transform);Call(router,"After",gearOwner,true);
                gt.GetMethod("RecordTopologyMutation",statics).Invoke(null,new object[]{gearCull,"Start"});
                Call(router,"Before",gearOwner,true);Object.DestroyImmediate(botGear);
            }
            Check(!(bool)Prop(p,"Cancelled")&&ReferenceEquals(retained,Get(engine,"_entries")),"handoff churn never discards registration");
            if(++cursors>10000)throw new Exception("Churn prevented finite handoff completion");
        }
        Check((int)gt.GetProperty("TopologyGeneration",statics).GetValue(null)==generation,"non-map light/culling churn leaves bake topology valid");
        var indices=(Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex");
        Check(indices.ContainsKey(late),"late loot discovered during handoff");
        var added=((System.Collections.IList)Get(engine,"_entries"))[indices[late]];
        Check(Object.Equals(Get(added,"loot"),lateOwner)&&((Bounds)Get(added,"rawBounds")).center==late.bounds.center,"late entry matches fresh owner/bounds registration");
        Check(((Queue<Component>)Get(engine,"_ownerQueue")).Count>0,"final concurrent mutations transfer to active owner queue without requiring quiescence");
        Restored(p,"absorbed handoff churn");
        Check(late.enabled&&!late.forceRenderingOff,"late handoff candidate exact restore");
    }
    string result="CHUNKED_HANDOFF_CPU_PASS checks="+checks+"; identical single-frame/one-cursor-per-frame CPU snapshot/seed/shared-shadow final states, cancellation at every CPU cursor, synchronous owner-prefix restore plus finite journal/revalidation, continuous owner/late-loot/non-map PC-light churn without registration restart, active-queue transfer, exact renderer/shadow/group/global/writer restore. Native-light eligibility/worker behavior remains covered separately by PcLightHandoffFixture. No live visual/GPU/performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/chunked-handoff-cpu.txt",result);return result;
}
finally
{
    foreach(var p in pending)Call(p,"Cancel");
    NativeSet(worker,"disableWorkThread",originalWorker);NativeSet(switcher,"AllowRuntimeUpdate",originalSwitchers);
    foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);
}
