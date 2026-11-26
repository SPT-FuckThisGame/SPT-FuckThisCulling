// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=new GameObject(name);objects.Add(go);return go;}
object Engine(int capacity)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the registry and coverage audit read.
    var settings=KitSettings(a,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("PreservedShadowRadius",0f),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("MaxUnownedDynamicRefreshesPerFrame",128),("MaxDynamicAuditMilliseconds",2f),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("StaticBoundsPadding",-1f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("PreservedShadowMinDiameter",0f));
    return KitEngine(a,capacity,settings,KitHost(a,null,"D"),null);
}
// The registry record owns the owner components now; swap one member of its Owners value (a readonly struct) in place of the former entry field write.
void SetOwner(object e,int slot,string owner,object value){var record=((System.Collections.IList)KitGet(KitRegistry(e),"_records"))[slot];var owners=KitGet(record,"owners");KitSet(owners,owner,value);KitSet(record,"owners",owners);}
// Coverage policy of the slot's current registry facts (SlotLifecycle.CoverageEligible takes the facts, not the slot).
bool CoverageEligible(object e,int slot)=>(bool)KitCall(KitLifecycle(e),"CoverageEligible",KitCall(KitRegistry(e),"CoverageFacts",slot));
try
{
    var template=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(template);
    var mesh=template.GetComponent<MeshFilter>().sharedMesh;var material=template.GetComponent<MeshRenderer>().sharedMaterial;
    const int count=10507;var engine=Engine(count);var settings=KitSettingsOf(engine);
    for(int i=0;i<count;i++)
    {
        var go=Cube("HiZ bounded audit "+i);go.transform.position=new Vector3(i%128*3,0,i/128*3);
        var filter=go.AddComponent<MeshFilter>();filter.sharedMesh=mesh;var renderer=go.AddComponent<MeshRenderer>();renderer.sharedMaterial=material;
        KitAddCandidate(engine,renderer);
    }
    // No engine method claims 10507 renderers without proof traffic, so the fixture seeds the ledger through RendererSuppression's private writer, resolved once.
    var writer=KitLedgerWriter(engine);var writerType=writer.GetType();
    var captureBaseline=writerType.GetMethod("CaptureBaseline",KitAll);var setAppliedShadow=writerType.GetMethod("SetAppliedShadow",KitAll);
    var setOwned=writerType.GetMethod("SetOwned",KitAll);var addOwned=writerType.GetMethod("AddOwned",KitAll);var incrementSuppressed=writerType.GetMethod("IncrementSuppressed",KitAll);
    for(int i=0;i<count;i++)
    {
        var r=KitRenderer(engine,i);captureBaseline.Invoke(writer,new object[]{i,r.shadowCastingMode});setAppliedShadow.Invoke(writer,new object[]{i,r.shadowCastingMode});
        setOwned.Invoke(writer,new object[]{i,true});r.forceRenderingOff=true;addOwned.Invoke(writer,new object[]{i});incrementSuppressed.Invoke(writer,new object[]{0});
    }
    KitCallAny(engine,"RefreshCoverage");int first=(int)KitGetAny(engine,"CoverageAuditChecks");
    Check(first>0&&first<=128,"10507 held entries have bounded audit count");
    KitCallAny(engine,"RefreshCoverage");
    Check((int)KitGetAny(engine,"CoverageAuditChecks")==first,"repeated callbacks share frame budget; no pre-render sweep");
    Check(KitOwnedCount(engine)==count,"unchanged ownership remains held");
    int before=KitVersion(engine,count-1);objects[count].transform.position+=Vector3.one*10;
    KitCallAny(engine,"BeforeOwnerMutation",objects[count].transform,false);
    Check(!KitOwned(engine,count-1),"lifecycle hook restores outside audit slice immediately");
    Check(KitVersion(engine,count-1)>before,"lifecycle hook invalidates pending/inflight proof");
    // Force the cursor to the last entry to check the bounded fallback for an
    // unknown transform write, including while the visibility snapshot is held.
    int lastVersion=KitVersion(engine,count-2);objects[count-1].transform.position+=Vector3.one*10;
    KitSet(KitAudit(engine),"_refreshCursor",count-2);KitSetAny(engine,"_coverageFrame",-1);KitSet(engine,"Frozen",true);KitCallAny(engine,"RefreshCoverage");
    Check(!KitOwned(engine,count-2)&&KitVersion(engine,count-2)>lastVersion,"bounded fallback releases unhooked motion while frozen");
    KitSet(engine,"Frozen",false);KitSet(settings,"MaxDynamicAuditMilliseconds._typedValue",.15f);
    var rigid=objects[1].AddComponent<Rigidbody>();rigid.isKinematic=true;SetOwner(engine,0,"Body",rigid);
    Check(!CoverageEligible(engine,0),"unhooked physics driver stays visible");SetOwner(engine,0,"Body",null);
    var animator=objects[1].AddComponent<Animator>();SetOwner(engine,0,"Animator",animator);
    Check(!CoverageEligible(engine,0),"unhooked animation driver stays visible");SetOwner(engine,0,"Animator",null);
    long invalidationsBeforeMeasure=(long)KitGetAny(engine,"CoverageInvalidations");
    var timings=new List<double>();int maxChecks=0;
    // Resolved once so the timing excludes the kit's per-call method scan.
    var refreshOwner=KitOwner(engine,"RefreshCoverage");var refreshCoverage=refreshOwner.GetType().GetMethod("RefreshCoverage",KitAll);
    for(int i=0;i<40;i++)
    {
        KitSetAny(engine,"_coverageFrame",-1);var timer=System.Diagnostics.Stopwatch.StartNew();
        refreshCoverage.Invoke(refreshOwner,null);timer.Stop();
        if(i>=8)timings.Add(timer.Elapsed.TotalMilliseconds);
        maxChecks=Math.Max(maxChecks,(int)KitGetAny(engine,"CoverageAuditChecks"));
    }
    Check(maxChecks<=128,"count bound holds across frames");
    Check((long)KitGetAny(engine,"CoverageInvalidations")==invalidationsBeforeMeasure,"stationary passes do not invalidate geometry");
    var lootRoot=new GameObject("HiZ settled-loot hook owner");objects.Add(lootRoot);lootRoot.SetActive(false);
    var loot=lootRoot.AddComponent<EFT.Interactive.LootItem>();
    for(int i=0;i<count;i++){SetOwner(engine,i,"Loot",loot);KitCall(KitLifecycle(engine),"SyncCoverageAudit",i);}
    Check((int)KitGetAny(engine,"AuditedDynamicCount")==0,"10507 settled loot entries have no periodic audit membership");
    KitSetAny(engine,"_coverageFrame",-1);KitCallAny(engine,"RefreshCoverage");
    Check((int)KitGetAny(engine,"CoverageAuditChecks")==0,"settled loot causes zero periodic geometry checks");
    SetOwner(engine,0,"Loot",null);KitCall(KitLifecycle(engine),"SyncCoverageAudit",0);
    Check((int)KitGetAny(engine,"AuditedDynamicCount")==1,"unknown owner re-enters bounded fallback");
    KitRetire(engine,0);Check((int)KitGetAny(engine,"AuditedDynamicCount")==0,"retirement removes audit membership");
    timings.Sort();string result="BOUNDED_COVERAGE_PASS checks="+checks+" dynamic="+count+" maxAudits="+maxChecks+" combinedCullRenderMeanMs="+timings.Average()+" p50="+timings[timings.Count/2]+" max="+timings.Last();
    System.IO.File.WriteAllText("@@OUT@@/bounded-coverage-0.1.7.txt",result);return result;
}
finally{foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);}
