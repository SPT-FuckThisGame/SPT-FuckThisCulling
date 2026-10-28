// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var et=a.GetType("FuckThisCulling.VisibilityEngine",true);var ht=a.GetType("FuckThisCulling.Plugin",true);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
// Each explicit refresh models a fresh game frame; shared-frame budgets have a separate fixture.
object Call(object o,string n,params object[] args){if(n=="RefreshCoverage")Set(o,"coverageFrame",-1);return o.GetType().GetMethod(n,flags).Invoke(o,args);}
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    var h=Empty(ht);Set(h,"<Mode>k__BackingField",Enum.Parse(a.GetType("FuckThisCulling.TestMode"),"D"));
    Set(h,"debugSetting",Config(false));Set(h,"<Directory>k__BackingField","@@OUT@@/coverage-trace-fixture");
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(h,n,Config(true));
    Set(h,"KeepShadows",Config(false));Set(h,"CoverJitterCycle",Config(false));Set(h,"StableQueries",Config(1));Set(h,"BoundsScale",Config(1.05f));Set(h,"BoundsPadding",Config(.75f));Set(h,"HideBudget",Config(256));Set(h,"DisabledCheckBudget",Config(32));
    var engine=Empty(et);Set(engine,"host",h);Set(engine,"pc",Activator.CreateInstance(a.GetType("FuckThisCulling.PcGeometryGate"),true));Set(engine,"mask",-1);Set(engine,"registryReady",true);Set(engine,"generation",1);Set(engine,"pendingHead",-1);Set(engine,"pendingTail",-1);Set(engine,"budgetFrame",-1);Set(engine,"coverageFrame",-1);
    foreach(string n in new[]{"entries","owned","desired","retry","waiting","levels","rendererIndex","ownerEntries","scanSeen","dynamicEntries","dirtyBounds","freeDynamicEntries","ownerQueue","queuedOwners","retiredOwners","activationDeadline"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"boxes",Array.CreateInstance(boxType,capacity));Set(engine,"applyQueue",new int[capacity]);Set(engine,"slots",Array.CreateInstance(slotType,3));Set(engine,"deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));return engine;
}
var engine=Engine(8);var host=Get(engine,"host");Set(host,"StableQueries",Config(4));Set(host,"CoverJitterCycle",Config(true));Set(engine,"queryInterval",2);
var go=Cube("HiZ cadence phase proof");var r=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);
var entries=(System.Collections.IList)Get(engine,"entries");var e=entries[0];int token=0;
var taa=typeof(UnityEngine.Rendering.PostProcessing.TemporalAntialiasing);var phaseCount=taa.GetField("k_SampleCount",BindingFlags.Public|BindingFlags.Static);int oldPhases=(int)phaseCount.GetValue(null);
var repeat=taa.GetProperty("JitterSamplesGeneratorRepeatCount",BindingFlags.Public|BindingFlags.Static);int oldRepeat=(int)repeat.GetValue(null);
void Consume(int phase,byte state=1)
{
    var slot=Activator.CreateInstance(slotType,true);Set(slot,"token",++token);Set(slot,"jitterPhase",phase);Set(slot,"jitterPhases",4);Set(slot,"queryProjection",Matrix4x4.identity);Set(engine,"retained",slot);Set(engine,"budgetFrame",-1);Call(engine,"ConsumeData",new uint[]{0,0,0,0,state,0},false);
}
try
{
    phaseCount.SetValue(null,4);repeat.SetValue(null,1);
    foreach(int p in new[]{0,2,0,2,0,2,0,2})Consume(p);
    Check(!r.forceRenderingOff&&(bool)Get(e,"waiting")&&(long)Get(engine,"PhaseCoverageHolds")>0,"aliased half-cycle samples cannot hide despite enough accepted queries");
    Consume(1);Check(!r.forceRenderingOff,"one missing native jitter phase still blocks admission");Consume(3);Check(r.forceRenderingOff,"all actual jitter phases plus minimum evidence permit hide");
    Consume(0,0);Check(!r.forceRenderingOff,"visible result still reveals immediately at lower query frequency");
    foreach(int p in new[]{0,0,0,0})Consume(p);Check(!r.forceRenderingOff,"new proof cannot borrow phase observations before its start");
    foreach(int p in new[]{1,2,3})Consume(p);Check(r.forceRenderingOff,"new proof admits once its own window covers every phase");
    Consume(0,0);Set(engine,"queryInterval",1);for(int i=0;i<4;i++)Consume(-1);Check(r.forceRenderingOff,"every-frame baseline retains existing minimum-sample behavior");
    Set(engine,"queryInterval",2);Call(engine,"ResetPhaseCoverage");Consume(0,0);for(int i=0;i<8;i++)Consume(-1);Check(!r.forceRenderingOff,"unknown AA phase at reduced rate fails open for new hiding");
    var slot=Activator.CreateInstance(slotType,true);Set(slot,"jitterPhases",18);
    foreach(int interval in new[]{2,3,4})
    {
        Set(engine,"queryInterval",interval);Set(engine,"cadenceQueries",0);
        int period=18/(interval==3?3:2);
        for(int i=1;i<=period;i++){Call(engine,"SubmittedCadence",slot);int gap=(int)Get(engine,"nextQueryFrame")-Time.frameCount;Check(gap==interval+(i==period?1:0),"phase-rotating cadence gap "+interval+" sample "+i);}
    }
    var cadenceType=a.GetType("FuckThisCulling.QueryCadence");var cadenceConfig=Empty(generic.MakeGenericType(cadenceType));Set(cadenceConfig,"_typedValue",Enum.Parse(cadenceType,"EveryFrame"));Set(host,"Cadence",cadenceConfig);
    long writes=(long)Get(engine,"StateWrites");int oldGeneration=(int)Get(engine,"generation");Call(engine,"SyncQueryCadence");Check((int)Get(engine,"queryInterval")==1&&(long)Get(engine,"StateWrites")==writes,"live cadence change never rewrites renderer state");
    Check((int)Get(engine,"generation")==oldGeneration+1&&(bool)Get(engine,"classificationInvalid")&&Get(engine,"retained")==null,"cadence cutover discards old packet generation and requests fresh classification while preserving actual geometry");
    string result="QUERY_CADENCE_CPU_PASS checks="+checks+"; phase alias rejection, fresh-window coverage, immediate reveal, every-frame baseline, unknown-phase fail-open and rotating2/3/4-frame gaps. No client latency/FPS claim.";
    System.IO.File.WriteAllText("@@OUT@@/query-cadence-cpu.txt",result);return result;
}
finally{phaseCount.SetValue(null,oldPhases);repeat.SetValue(null,oldRepeat);Call(engine,"RestoreAll");foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
