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
var engine=Engine(8);var host=Get(engine,"host");Set(host,"StableQueries",Config(1));Set(engine,"gpuChanges",true);Set(engine,"compactWords",6);Set(engine,"dirtyMaskWords",1);Set(engine,"lastDecodedToken",-1);
var go=Cube("HiZ GPU mask chain cube");var r=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);
var entries=(System.Collections.IList)Get(engine,"entries");var e=entries[0];var slots=(Array)Get(engine,"slots");
object Packet(int token,byte raw,int predecessor,uint mask)
{
    var s=Activator.CreateInstance(slotType,true);Set(s,"token",token);Set(s,"generation",1);Set(s,"data",new uint[]{0,0,0,(uint)token,raw,0,(uint)predecessor,mask});Set(s,"queryProjection",Matrix4x4.identity);Call(engine,"SnapshotCoverage",s);slots.SetValue(s,0);return s;
}
void Consume(object s){Set(engine,"retained",s);Set(engine,"budgetFrame",-1);Call(engine,"ConsumeRetained","");}
try
{
    Consume(Packet(1,1,0,1));Check(r.forceRenderingOff&&(long)Get(engine,"GpuMaskFallbacks")==1,"first GPU packet establishes full CPU baseline");
    Consume(Packet(3,0,2,0));Check(!r.forceRenderingOff&&(long)Get(engine,"GpuMaskFallbacks")==2,"dropped visible predecessor with empty GPU mask still reveals through full fallback");
    Consume(Packet(4,1,3,1));Check(r.forceRenderingOff&&(long)Get(engine,"GpuMaskQueries")==1,"consecutive predecessor uses dirty mask and normal hide proof");
    var guarded=Packet(5,1,4,0);Call(engine,"InvalidateEntry",0);Consume(guarded);
    Check(!r.forceRenderingOff&&((uint[])Get(guarded,"data"))[4]==(22u<<2|2u),"current CPU geometry guard uses sparse repair and uncertainty");
    long fallback=(long)Get(engine,"GpuMaskFallbacks");Consume(Packet(6,1,5,0));
    Check(r.forceRenderingOff&&(long)Get(engine,"GpuMaskFallbacks")==fallback&&(int)Get(engine,"ScanRepairWords")==1,"packet after a CPU guard repairs one word even when GPU raw state never changed");
    Consume(Packet(7,3,6,1));Check(r.forceRenderingOff&&((int[])Get(engine,"InFrustum"))[0]==0,"GPU frustum-only delta retains owned hidden state");
    Call(engine,"RestoreAll");fallback=(long)Get(engine,"GpuMaskFallbacks");Consume(Packet(8,3,7,0));
    Check(!r.forceRenderingOff&&!(bool)Get(e,"desired")&&(long)Get(engine,"GpuMaskFallbacks")==fallback,"CPU ownership force is processed sparsely despite empty GPU mask");
    Consume(Packet(9,1,8,1));Check(r.forceRenderingOff,"chain resumes after forced fallback without missed visibility");
    var ct=a.GetType("FuckThisCulling.VisibilityDeltaCache");var cache=Activator.CreateInstance(ct,flags,null,new object[]{260},null);const int words=65,maskOffset=69;
    var baseline=new uint[72];for(int w=0;w<words;w++)baseline[4+w]=0x01010101;
    for(int w=0;w<words;w++)
    {
        Call(cache,"Reset");Call(cache,"Update",baseline,4);var data=(uint[])baseline.Clone();data[4+w]=0;data[maskOffset+w/32]=1u<<(w&31);var before=(uint[])data.Clone();
        Check((bool)Call(cache,"UpdateGpuMask",data,maskOffset,4),"dirty-bit index accepted "+w);
        Check((int)ct.GetProperty("ChangedCount",flags).GetValue(cache)==4&&(byte)Call(cache,"GetRawState",w*4)==0,"dirty-bit maps exact four renderer lanes "+w);
        Check(data.SequenceEqual(before),"GPU mask path never mutates packet "+w);
    }
    var bad=(uint[])baseline.Clone();bad[maskOffset+2]=2;
    bool refused=false;try{Call(cache,"UpdateGpuMask",bad,maskOffset,4);}catch(TargetInvocationException ex){refused=ex.InnerException is ArgumentException;}Check(refused,"dirty bits outside last word capacity are rejected before processing");
    Call(cache,"Reset");Call(cache,"Update",baseline,4);Call(cache,"SetOcclusionIgnored",0,true);var same=(uint[])baseline.Clone();
    Check((bool)Call(cache,"UpdateGpuMask",same,maskOffset,4)&&(byte)Call(cache,"GetRawState",0)==0,"pending ignore force merges into sparse mask");
    Check((bool)Call(cache,"UpdateGpuMask",same,maskOffset,4)&&(byte)Call(cache,"GetRawState",0)==0,"unchanged GPU words preserve canonical ignored visibility");
    Call(cache,"Reset");Call(cache,"Update",baseline,4);var dense=new uint[72];dense[maskOffset]=dense[maskOffset+1]=uint.MaxValue;dense[maskOffset+2]=1;
    Check(!(bool)Call(cache,"UpdateGpuMask",dense,maskOffset,4)&&(int)ct.GetProperty("LastScanMode",flags).GetValue(cache)==3&&(int)ct.GetProperty("ChangedCount",flags).GetValue(cache)==260,"dense dirty lists safely choose full scan and preserve every change");
    string result="GPU_CHANGE_CHAIN_CPU_PASS checks="+checks+"; predecessor gaps/reversions, current and previous geometry guards, ownership forces, chain resume, all65 mask-bit positions, packet immutability, tails and ignored visibility. Native renderer flags tested; no GPU performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/gpu-change-chain-cpu.txt",result);return result;
}
finally{Call(engine,"RestoreAll");foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
