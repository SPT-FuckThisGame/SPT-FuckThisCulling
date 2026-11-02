// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var modPaths=a.GetType("FuckThisCulling.ModPaths",true);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the registry and consumer read.
    var settings=KitSettings(a,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("KeepShadows",false),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("StaticBoundsPadding",-1f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("PreservedShadowMinDiameter",0f));
    KitSet(modPaths,"_pluginDir","@@OUT@@/coverage-trace-fixture");
    return KitEngine(a,capacity,settings,KitHost(a,null,"D"),null);
}
var engine=Engine(8);KitSet(engine,"_compactWords",6);KitSet(engine,"_dirtyMaskWords",1);KitSet(engine,"_words",8);KitSet(engine,"_lastDecodedToken",-1);
var go=Cube("HiZ GPU mask chain cube");var r=go.GetComponent<MeshRenderer>();KitAddCandidate(engine,r);
var entries=(System.Collections.IList)KitGet(engine,"_entries");var e=entries[0];var slots=(Array)KitGet(engine,"_slots");
object Packet(int token,byte raw,int predecessor,uint mask)
{
    var s=KitPacket(engine,new uint[]{0,0,0,(uint)token,raw,0,(uint)predecessor,mask},(uint)token);slots.SetValue(s,0);return s;
}
void Consume(object s){KitSet(engine,"_retained",s);KitSet(engine,"_budgetFrame",-1);KitCall(engine,"ConsumeRetained","");}
try
{
    Consume(Packet(1,1,0,1));Check(r.forceRenderingOff&&(long)KitGet(engine,"GpuMaskQueries")==0,"first GPU packet establishes full CPU baseline");
    Consume(Packet(3,0,2,0));Check(!r.forceRenderingOff&&(long)KitGet(engine,"GpuMaskQueries")==0,"dropped visible predecessor with empty GPU mask still reveals through full fallback");
    Consume(Packet(4,1,3,1));Check(r.forceRenderingOff&&(long)KitGet(engine,"GpuMaskQueries")==1,"consecutive predecessor uses dirty mask and normal hide proof");
    var guarded=Packet(5,1,4,0);KitCall(engine,"InvalidateEntry",0);Consume(guarded);
    Check(!r.forceRenderingOff&&((uint[])KitGet(guarded,"data"))[4]==(22u<<2|2u),"current CPU geometry guard uses sparse repair and uncertainty");
    long queries=(long)KitGet(engine,"GpuMaskQueries");Consume(Packet(6,1,5,0));
    Check(r.forceRenderingOff&&(long)KitGet(engine,"GpuMaskQueries")==queries+1&&(int)KitGet(engine,"ScanRepairWords")==1,"packet after a CPU guard repairs one word even when GPU raw state never changed");
    Consume(Packet(7,3,6,1));Check(r.forceRenderingOff&&((int[])KitGet(engine,"InFrustum"))[0]==0,"GPU frustum-only delta retains owned hidden state");
    KitRestoreAll(engine);queries=(long)KitGet(engine,"GpuMaskQueries");Consume(Packet(8,3,7,0));
    Check(!r.forceRenderingOff&&!(bool)KitGet(e,"desired")&&(long)KitGet(engine,"GpuMaskQueries")==queries+1,"CPU ownership force is processed sparsely despite empty GPU mask");
    Consume(Packet(9,1,8,1));Check(r.forceRenderingOff,"chain resumes after forced fallback without missed visibility");
    var ct=a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache");var cache=Activator.CreateInstance(ct,KitInstance,null,new object[]{260},null);const int words=65,maskOffset=69;
    var baseline=new uint[72];for(int w=0;w<words;w++)baseline[4+w]=0x01010101;
    for(int w=0;w<words;w++)
    {
        KitCall(cache,"Reset");KitCall(cache,"Update",baseline,4);var data=(uint[])baseline.Clone();data[4+w]=0;data[maskOffset+w/32]=1u<<(w&31);var before=(uint[])data.Clone();
        Check((bool)KitCall(cache,"UpdateGpuMask",data,maskOffset,4),"dirty-bit index accepted "+w);
        Check((int)KitGet(cache,"ChangedCount")==4&&(byte)KitCall(cache,"GetRawState",w*4)==0,"dirty-bit maps exact four renderer lanes "+w);
        Check(data.SequenceEqual(before),"GPU mask path never mutates packet "+w);
    }
    var bad=(uint[])baseline.Clone();bad[maskOffset+2]=2;
    bool refused=false;try{KitCall(cache,"UpdateGpuMask",bad,maskOffset,4);}catch(Exception ex){refused=ex.InnerException is ArgumentException;}Check(refused,"dirty bits outside last word capacity are rejected before processing");
    KitCall(cache,"Reset");KitCall(cache,"Update",baseline,4);var dense=new uint[72];dense[maskOffset]=dense[maskOffset+1]=uint.MaxValue;dense[maskOffset+2]=1;
    Check(!(bool)KitCall(cache,"UpdateGpuMask",dense,maskOffset,4)&&(int)KitGet(cache,"LastScanMode")==3&&(int)KitGet(cache,"ChangedCount")==260,"dense dirty lists safely choose full scan and preserve every change");
    string result="GPU_CHANGE_CHAIN_CPU_PASS checks="+checks+"; predecessor gaps/reversions, current and previous geometry guards, ownership forces, chain resume, all65 mask-bit positions, packet immutability and tails. Native renderer flags tested; no GPU performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/gpu-change-chain-cpu.txt",result);return result;
}
finally{KitRestoreAll(engine);KitSet(modPaths,"_pluginDir",null);foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
