// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=a.GetType("FuckThisCulling.Plugin",true);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
object Call(object o,string n,params object[] args)=>o.GetType().GetMethod(n,flags).Invoke(o,args);
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=new GameObject(name);objects.Add(go);return go;}
object Engine(int capacity)
{
    var h=Empty(ht);Set(h,"<Mode>k__BackingField",Enum.Parse(a.GetType("FuckThisCulling.TestMode"),"D"));
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(h,n,Config(true));
    Set(h,"KeepShadows",Config(false));Set(h,"CoverJitterCycle",Config(false));Set(h,"StableQueries",Config(1));Set(h,"BoundsScale",Config(1.05f));Set(h,"BoundsPadding",Config(.75f));Set(h,"HideBudget",Config(256));Set(h,"MaxExternalStatusChecksPerFrame",Config(32));
    var engine=Empty(et);Set(engine,"_host",h);Set(engine,"_pc",Activator.CreateInstance(a.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate"),true));Set(engine,"_mask",-1);Set(engine,"_registryReady",true);Set(engine,"_generation",1);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);Set(engine,"_budgetFrame",-1);Set(engine,"_coverageFrame",-1);
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"_boxes",Array.CreateInstance(boxType,capacity));Set(engine,"_applyQueue",new int[capacity]);Set(engine,"_slots",Array.CreateInstance(slotType,3));Set(engine,"_deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));return engine;
}
try
{
    var template=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(template);
    var mesh=template.GetComponent<MeshFilter>().sharedMesh;var material=template.GetComponent<MeshRenderer>().sharedMaterial;
    const int count=10507;var engine=Engine(count);var host=Get(engine,"_host");
    Set(host,"MaxUnownedDynamicRefreshesPerFrame",Config(128));Set(host,"MaxDynamicAuditMilliseconds",Config(2f));
    for(int i=0;i<count;i++)
    {
        var go=Cube("HiZ bounded audit "+i);go.transform.position=new Vector3(i%128*3,0,i/128*3);
        var filter=go.AddComponent<MeshFilter>();filter.sharedMesh=mesh;var renderer=go.AddComponent<MeshRenderer>();renderer.sharedMaterial=material;
        Call(engine,"AddCandidate",renderer,filter,renderer.sharedMaterials);
    }
    var entries=(System.Collections.IList)Get(engine,"_entries");var owned=(List<int>)Get(engine,"_owned");
    for(int i=0;i<count;i++)
    {
        var e=entries[i];var r=(MeshRenderer)Get(e,"renderer");Set(e,"oldShadow",r.shadowCastingMode);Set(e,"appliedShadow",r.shadowCastingMode);
        Set(e,"owned",true);Set(e,"ownedIndex",i);r.forceRenderingOff=true;owned.Add(i);
    }
    ((int[])Get(engine,"Suppressed"))[0]=count;
    Call(engine,"RefreshCoverage");int first=(int)Get(engine,"CoverageAuditChecks");
    Check(first>0&&first<=128,"10507 held entries have bounded audit count");
    Call(engine,"RefreshCoverage");
    Check((int)Get(engine,"CoverageAuditChecks")==first,"repeated callbacks share frame budget; no pre-render sweep");
    Check(owned.Count==count,"unchanged ownership remains held");
    int before=(int)Get(entries[count-1],"version");objects[count].transform.position+=Vector3.one*10;
    Call(engine,"BeforeOwnerMutation",objects[count].transform,false);
    Check(!(bool)Get(entries[count-1],"owned"),"lifecycle hook restores outside audit slice immediately");
    Check((int)Get(entries[count-1],"version")>before,"lifecycle hook invalidates pending/inflight proof");
    // Force the cursor to the last entry to check the bounded fallback for an
    // unknown transform write, including while the visibility snapshot is held.
    var last=entries[count-2];int lastVersion=(int)Get(last,"version");objects[count-1].transform.position+=Vector3.one*10;
    Set(engine,"_refreshCursor",count-2);Set(engine,"_coverageFrame",-1);Set(engine,"<Frozen>k__BackingField",true);Call(engine,"RefreshCoverage");
    Check(!(bool)Get(last,"owned")&&(int)Get(last,"version")>lastVersion,"bounded fallback releases unhooked motion while frozen");
    Set(engine,"<Frozen>k__BackingField",false);Set(host,"MaxDynamicAuditMilliseconds",Config(.15f));
    var rigid=objects[1].AddComponent<Rigidbody>();rigid.isKinematic=true;Set(entries[0],"body",rigid);
    Check(!(bool)Call(engine,"CoverageEligible",entries[0]),"unhooked physics driver stays visible");Set(entries[0],"body",null);
    var animator=objects[1].AddComponent<Animator>();Set(entries[0],"animator",animator);
    Check(!(bool)Call(engine,"CoverageEligible",entries[0]),"unhooked animation driver stays visible");Set(entries[0],"animator",null);
    long invalidationsBeforeMeasure=(long)Get(engine,"CoverageInvalidations");
    var timings=new List<double>();int maxChecks=0;
    for(int i=0;i<40;i++)
    {
        Set(engine,"_coverageFrame",-1);var timer=System.Diagnostics.Stopwatch.StartNew();
        Call(engine,"RefreshCoverage");timer.Stop();
        if(i>=8)timings.Add(timer.Elapsed.TotalMilliseconds);
        maxChecks=Math.Max(maxChecks,(int)Get(engine,"CoverageAuditChecks"));
    }
    Check(maxChecks<=128,"count bound holds across frames");
    Check((long)Get(engine,"CoverageInvalidations")==invalidationsBeforeMeasure,"stationary passes do not invalidate geometry");
    var lootRoot=new GameObject("HiZ settled-loot hook owner");objects.Add(lootRoot);lootRoot.SetActive(false);
    var loot=lootRoot.AddComponent<EFT.Interactive.LootItem>();
    for(int i=0;i<count;i++){Set(entries[i],"loot",loot);Call(engine,"SyncCoverageAudit",i);}
    Check((int)et.GetProperty("AuditedDynamicCount",flags).GetValue(engine)==0,"10507 settled loot entries have no periodic audit membership");
    Set(engine,"_coverageFrame",-1);Call(engine,"RefreshCoverage");
    Check((int)Get(engine,"CoverageAuditChecks")==0,"settled loot causes zero periodic geometry checks");
    Set(entries[0],"loot",null);Call(engine,"SyncCoverageAudit",0);
    Check((int)et.GetProperty("AuditedDynamicCount",flags).GetValue(engine)==1,"unknown owner re-enters bounded fallback");
    Call(engine,"RetireEntry",0);Check((int)et.GetProperty("AuditedDynamicCount",flags).GetValue(engine)==0,"retirement removes audit membership");
    timings.Sort();string result="BOUNDED_COVERAGE_PASS checks="+checks+" dynamic="+count+" maxAudits="+maxChecks+" combinedCullRenderMeanMs="+timings.Average()+" p50="+timings[timings.Count/2]+" max="+timings.Last();
    System.IO.File.WriteAllText("@@OUT@@/bounded-coverage-0.1.7.txt",result);return result;
}
finally{foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);}
