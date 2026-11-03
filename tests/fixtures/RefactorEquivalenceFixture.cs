// Differential equivalence of the frozen aac2d6a baseline DLL (artifacts/baseline/aac2d6a) and the current DLL: 600 scripted consume steps over 64 real
// MeshRenderers (lanes 0-7 static in two LODGroups of four with deterministic hidden-LOD dwell and behind hides; lanes 8-63 dynamic with slot reuse; external writes,
// RestoreAll, other-camera restore), compared after every step. CPU only.
// A baseline=current run (identical=1) validates the harness and is never equivalence evidence. Three runs share one invocation: main, control (a), control (b).
if(EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("Refactor equivalence fixture requires already-paused Edit mode.");
const string key="FuckThisCulling.RefactorEquivalenceV1";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Refactor equivalence fixture is already running; inspect before rerunning");
// Negative control (b): the current world runs with this setting changed. If it does not trip on aac2d6a, switch to HideBudget=1 (baseline 8) and keep this note.
const string ControlSetting="StableQueries";const int ControlValue=3;
const int Steps=600,Lanes=64;
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Refactor equivalence fixture: "+why);}
var objects=new List<UnityEngine.Object>();
// ---------------------------------------------------------------------------------------------------------------------------------------
// FROZEN: aac2d6a baseline; never edit
// Boundary: this line down to "END FROZEN". It addresses aac2d6a members by their aac2d6a names and uses only KitEmpty/KitGet/KitSet/KitCall/KitNew, never
// KitSettings/KitHost/KitEngine or a semantic accessor, which will track the refactored layout. aac2d6a members named here:
//   Plugin: <Config>k__BackingField, <Mode>k__BackingField, BindSettings(), Config, DisableHiddenLodGroups (ConfigEntry<bool>.Value/_typedValue)
//   VisibilityEngine: _host _pc _entries _owned _desired _retry _waiting _levels _rendererIndex _ownerEntries _scanSeen _dynamicEntries _coverageAuditEntries
//     _dirtyBounds _freeDynamicEntries _ownerQueue _queuedOwners _retiredOwners _activationDeadline _lodGroups _disabledLodQueue _disabledLodActive
//     _disabledLodRenderers _disabledLodMembers _disabledLodShadowMembers Eligible InFrustum Suppressed AlreadyDisabled _mask _registryReady _generation
//     _pendingHead _pendingTail _budgetFrame _coverageFrame hideWarmupStartedAt _boxes _applyQueue _slots _deltaCache _disableLods _disabledLodBudgetFrame
//     _heldBits _heldDirtyMin _heldDirtyMax _compactWords _dirtyMaskWords _words _lastDecodedToken _retained StateWrites HideTransitions RestoreTransitions
//     CaptureShadowPolicy() BindPcDetailHooks() AddCandidate(MeshRenderer,MeshFilter,Material[]) RetireEntry(int) RestoreAll() SnapshotCoverage(Slot)
//     ConsumeRetained(string) PreCull(Camera); nested Entry (renderer, version, kind), Slot (token, generation, data, queryProjection), Box
//   VisibilityDeltaCache(int) constructor
//   Added for the LOD and behind paths: ReconcileSeedEntry(int) (the production per-entry finish of a pre-ready appended static entry), nested Entry.dynamic,
//     DisabledLodDwellSeconds (const), the _lodGroups states' hiddenSince/queued/queuedAt, and the counters DisabledLodApplies DisabledLodReleases
//     BehindQueuedTotal BehindAppliedTotal BehindRevealedTotal
// The engine block is DisabledLodCpuFixture.cs Engine(...) at aac2d6a verbatim (artifacts/baseline/src/tests/fixtures), with the host taken from BindSettings
// (a real ConfigFile instead of hand-set ConfigEntry stubs, so every entry carries its real default) and the packet-layout fields from
// GpuChangeChainCpuFixture.cs at aac2d6a (_compactWords/_dirtyMaskWords/_words as VisibilityEngine computes them, _lastDecodedToken=-1).
object BaseSettings(Assembly assembly,(string name,object value)[] overrides)
{
    var bep=Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
    var setPaths=bep.GetType("BepInEx.Paths",true).GetMethod("SetExecutablePath",BindingFlags.Static|BindingFlags.NonPublic)??throw new MissingMethodException("BepInEx.Paths","SetExecutablePath");
    setPaths.Invoke(null,new object[]{"@@SPT@@/EscapeFromTarkov.exe","@@OUT@@/kit/BepInEx",null,null});
    var config=Activator.CreateInstance(bep.GetType("BepInEx.Configuration.ConfigFile",true),new object[]{"@@OUT@@/baseline-"+Guid.NewGuid().ToString("N")+".cfg",false,null});
    KitSet(config,"SaveOnConfigSet",false);
    var plugin=KitEmpty(assembly.GetType("FuckThisCulling.Plugin",true));
    KitSet(plugin,"<Config>k__BackingField",config);KitCall(plugin,"BindSettings");
    foreach(var (name,value) in overrides)
    {
        var entry=KitGet(plugin,name)??throw new InvalidOperationException("baseline setting '"+name+"' is not bound");
        var valueType=entry.GetType().GetGenericArguments()[0];
        KitSet(entry,"Value",value);
        if(!Equals(KitGet(entry,"Value"),Convert.ChangeType(value,valueType)))KitSet(entry,"_typedValue",value);
    }
    KitSet(plugin,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode",true),"D"));
    return plugin;
}
object BaseEngine(Assembly assembly,int capacity,object host)
{
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    var et=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
    var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
    var deltaCacheType=assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache",true);
    var engine=KitEmpty(et);KitSet(engine,"_host",host);KitSet(engine,"_pc",Activator.CreateInstance(gt,true));
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_coverageAuditEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline","_lodGroups","_disabledLodQueue","_disabledLodActive","_disabledLodRenderers","_disabledLodMembers","_disabledLodShadowMembers"})
    {var field=et.GetField(n,flags)??throw new Exception("Missing engine field "+n);field.SetValue(engine,Activator.CreateInstance(field.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})KitSet(engine,n,new int[3]);
    KitSet(engine,"_mask",-1);KitSet(engine,"_registryReady",true);KitSet(engine,"_generation",1);KitSet(engine,"_pendingHead",-1);KitSet(engine,"_pendingTail",-1);
    KitSet(engine,"_budgetFrame",-1);KitSet(engine,"_coverageFrame",-1);KitSet(engine,"hideWarmupStartedAt",double.NaN);
    KitSet(engine,"_boxes",Array.CreateInstance(boxType,capacity));KitSet(engine,"_applyQueue",new int[capacity]);KitSet(engine,"_slots",Array.CreateInstance(slotType,3));
    KitSet(engine,"_deltaCache",Activator.CreateInstance(deltaCacheType,flags,null,new object[]{capacity},null));
    KitSet(engine,"_disableLods",(bool)KitGet(KitGet(host,"DisableHiddenLodGroups"),"Value"));KitSet(engine,"_disabledLodBudgetFrame",-1);
    // Two bits per lane (bit 0 held, bit 1 hidden); the engine's SyncHeldBit keeps them, the GPU upload is not exercised here.
    KitSet(engine,"_heldBits",new uint[(capacity+15)/16]);KitSet(engine,"_heldDirtyMin",int.MaxValue);KitSet(engine,"_heldDirtyMax",-1);
    int compact=4+(capacity+3)/4,dirty=((compact-4)+31)/32;
    KitSet(engine,"_compactWords",compact);KitSet(engine,"_dirtyMaskWords",dirty);KitSet(engine,"_words",compact+1+dirty);KitSet(engine,"_lastDecodedToken",-1);
    KitCall(engine,"CaptureShadowPolicy");KitCall(engine,"BindPcDetailHooks");return engine;
}
object BaseEntry(object engine,int slot)=>((System.Collections.IList)KitGet(engine,"_entries"))[slot];
int BaseRegister(object engine,MeshRenderer renderer)
{
    KitCall(engine,"AddCandidate",renderer,renderer.GetComponent<MeshFilter>(),renderer.sharedMaterials);
    var index=(System.Collections.IDictionary)KitGet(engine,"_rendererIndex");
    if(!index.Contains(renderer))throw new InvalidOperationException("baseline AddCandidate did not register '"+renderer.name+"'");
    return (int)index[renderer];
}
MeshRenderer BaseRenderer(object engine,int slot)=>(MeshRenderer)KitGet(BaseEntry(engine,slot),"renderer");
int BaseVersion(object engine,int slot)=>(int)KitGet(BaseEntry(engine,slot),"version");
int BaseKind(object engine,int slot)=>Convert.ToInt32(KitGet(BaseEntry(engine,slot),"kind"));
long BaseStat(object engine,string counterName)=>Convert.ToInt64(KitGet(engine,counterName));
int[] BaseCounts(object engine,string name)=>(int[])((int[])KitGet(engine,name)).Clone();
void BaseRetire(object engine,int slot)=>KitCall(engine,"RetireEntry",slot);
void BaseRestoreAll(object engine)=>KitCall(engine,"RestoreAll");
void BasePreCull(object engine,Camera camera)=>KitCall(engine,"PreCull",camera);
object BasePacket(object engine,uint[] data,uint token)
{
    var packet=KitNew(engine,"Slot");
    KitSet(packet,"token",token);KitSet(packet,"generation",KitGet(engine,"_generation"));KitSet(packet,"data",data);KitSet(packet,"queryProjection",Matrix4x4.identity);
    KitCall(engine,"SnapshotCoverage",packet);return packet;
}
// An in-flight packet lives in one of the three engine slots, so mutations after its snapshot mark it (InvalidateCoveragePackets).
void BaseStore(object engine,object packet,int index)=>((Array)KitGet(engine,"_slots")).SetValue(packet,index);
void BaseConsumePacket(object engine,object packet){KitSet(engine,"_retained",packet);KitSet(engine,"_budgetFrame",-1);KitCall(engine,"ConsumeRetained","");}
// Static registration, the pre-ready append path: AddCandidate with the registry not ready only appends the Entry (not dynamic); the _rendererIndex entry and the box,
// classification and eligibility bookkeeping are what StartupPreparation/ReconcileSeedEntry give an appended entry in production.
int BaseRegisterStatic(object engine,MeshRenderer renderer)
{
    KitSet(engine,"_registryReady",false);
    try{KitCall(engine,"AddCandidate",renderer,renderer.GetComponent<MeshFilter>(),renderer.sharedMaterials);}
    finally{KitSet(engine,"_registryReady",true);}
    int index=((System.Collections.IList)KitGet(engine,"_entries")).Count-1;
    ((System.Collections.IDictionary)KitGet(engine,"_rendererIndex")).Add(renderer,index);
    KitCall(engine,"ReconcileSeedEntry",index);
    return index;
}
bool BaseDynamic(object engine,int slot)=>(bool)KitGet(BaseEntry(engine,slot),"dynamic");
// The Editor clock cannot advance inside a snippet: before every consume, invalidate the per-frame LOD budget stamp and shift every queued group's dwell start and
// slot time one dwell into the past (as DisabledLodCpuFixture NextFrame/AgeAll), so group disabling no longer depends on wall-clock time.
void BaseAgeLodGroups(object engine)
{
    KitSet(engine,"_disabledLodBudgetFrame",Time.frameCount-1);
    float dwell=(float)KitStatic(engine.GetType(),"DisabledLodDwellSeconds");
    foreach(var state in ((System.Collections.IDictionary)KitGet(engine,"_lodGroups")).Values)
    {
        float since=(float)KitGet(state,"hiddenSince");if(!(bool)KitGet(state,"queued")||since<0f)continue;
        KitSet(state,"hiddenSince",since-dwell-1f);KitSet(state,"queuedAt",(float)KitGet(state,"queuedAt")-dwell-1f);
    }
}
// END FROZEN: aac2d6a baseline
// ---------------------------------------------------------------------------------------------------------------------------------------
void CurrentStore(object engine,object packet,int index)=>((Array)KitGet(KitPipeline(engine),"_slots")).SetValue(packet,index);
// Current-world counterparts of BaseRegisterStatic/BaseAgeLodGroups through the generic primitives (no kit accessor exists for either). The pre-ready append is the
// registry being closed (RendererRegistry.IsOpen false): AddCandidate stages the record; IndexStaged is the renderer-index step StartupPreparation performs.
int CurrentRegisterStatic(object engine,MeshRenderer renderer)
{
    var registry=KitRegistry(engine);
    KitSet(registry,"_open",false);
    try{KitCallAny(engine,"AddCandidate",renderer,renderer.GetComponent<MeshFilter>(),renderer.sharedMaterials);}
    finally{KitCall(registry,"Open");}
    int index=(int)KitGet(registry,"Count")-1;
    KitCall(registry,"IndexStaged",index);
    KitCall(KitLifecycle(engine),"ReconcileSeedEntry",index);
    return index;
}
void CurrentAgeLodGroups(object engine)
{
    var lods=KitDisabledLods(engine);
    KitSet(KitLodSwitch(engine),"_budgetFrame",Time.frameCount-1);
    float dwell=(float)KitStatic(lods.GetType(),"DwellSeconds");
    foreach(var state in ((System.Collections.IDictionary)KitGet(KitLodResolver(engine),"_groups")).Values)
    {
        float since=(float)KitGet(state,"hiddenSince");if(!(bool)KitGet(state,"queued")||since<0f)continue;
        KitSet(state,"hiddenSince",since-dwell-1f);KitSet(state,"queuedAt",(float)KitGet(state,"queuedAt")-dwell-1f);
    }
}
// The counters the baseline engine holds as fields: the LOD apply/release totals now live on the disabled-LOD controller, the rest stay engine counters.
long CurrentStat(object engine,string name)=>name=="DisabledLodApplies"?Convert.ToInt64(KitGet(KitDisabledLods(engine),"Applies")):name=="DisabledLodReleases"?Convert.ToInt64(KitGet(KitDisabledLods(engine),"Releases")):KitStat(KitOwner(engine,name),name);
// The packet layout this engine's capacity implies: states from word 4, then the predecessor token, then the dirty-word mask.
void CurrentLayout(object engine,int capacity)
{
    int compact=4+(capacity+3)/4,dirty=((compact-4)+31)/32;
    KitSet(KitPipeline(engine),"_compactWords",compact);KitSet(KitPipeline(engine),"_dirtyMaskWords",dirty);KitSet(KitPipeline(engine),"_words",compact+1+dirty);KitSet(KitDecoder(engine),"_lastDecodedToken",-1);
}
string Sha(byte[] bytes){using(var hash=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
// The ConfigFile behind a current-world settings object: every entry knows its file (the file also holds entries PluginSettings keeps as locals).
object CurrentConfig(object settings)=>KitGet(KitGet(settings,"StableQueries"),"ConfigFile");
List<string> ConfigSet(object config)
{
    var list=new List<string>();
    foreach(object entry in (Array)KitCall(config,"GetConfigEntries"))
    {
        var types=entry.GetType().GetGenericArguments();
        list.Add(string.Join("|",new[]{(string)KitGet(entry,"Definition.Section"),(string)KitGet(entry,"Definition.Key"),types.Length>0?types[0].FullName:"?",Convert.ToString(KitGet(entry,"DefaultValue"),System.Globalization.CultureInfo.InvariantCulture),(string)KitGet(entry,"Description.Description")}));
    }
    list.Sort(StringComparer.Ordinal);return list;
}
string BenchmarkHeader(Assembly assembly)
{
    // Benchmark.WriteColumnHeader per column, as Save() does, with zero shadow recorders (their count is capture-dependent).
    var type=assembly.GetType("FuckThisCulling.Diagnostics.Benchmark",true);var benchmark=KitEmpty(type);
    KitSet(benchmark,"_shadows",KitEmpty(assembly.GetType("FuckThisCulling.Diagnostics.ShadowRecorders",true)));
    KitSet(benchmark,"_render",KitEmpty(assembly.GetType("FuckThisCulling.Diagnostics.RenderRecorders",true)));
    var writer=new System.IO.StringWriter();int columns=((Array)KitStatic(type,"Columns")).Length;
    for(int c=0;c<columns;c++)KitCall(type,"WriteColumnHeader",writer,benchmark,c);
    return writer.ToString();
}
string FirstDifference(string a,string b)
{
    int i=0;while(i<a.Length&&i<b.Length&&a[i]==b[i])i++;
    return "baseline "+a.Length+" chars, current "+b.Length+" chars, first difference at "+i+": ..."+(i<a.Length?a.Substring(i,Math.Min(48,a.Length-i)):"<end>")+" / ..."+(i<b.Length?b.Substring(i,Math.Min(48,b.Length-i)):"<end>");
}
// The script is generated once and replayed in both worlds: xorshift32 seed 0xC0FFEE; lane bytes are state|reason<<2.
uint seed=0xC0FFEEu;
uint Next(){seed^=seed<<13;seed^=seed>>17;seed^=seed<<5;return seed;}
var script=new byte[Steps+1][];var tokens=new uint[Steps+1];script[0]=new byte[Lanes];
for(int s=1;s<=Steps;s++)
{
    var states=new byte[Lanes];
    for(int l=0;l<Lanes;l++)
    {
        uint v=Next()%100;
        states[l]=v<40?(byte)1:v<80?(byte)0:v<90?(byte)2:v<95?(byte)(3|10<<2):(byte)(3|(48+(int)(Next()%8))<<2);
    }
    // Coverage overlay (the draws above are untouched): in blocks of 12 steps, block%4==0 holds group 0's lanes and block%4==1 group 1's lanes occluded (state 1)
    // for the first 8 steps, so a whole LODGroup is hidden long enough to be disabled and is revealed again when the block ends.
    int block=s/12;if(block%4<2&&s%12<8)for(int m=0;m<4;m++)states[(block%4)*4+m]=1;
    script[s]=states;tokens[s]=s%50==0?tokens[s-1]:s%97==0?tokens[s-1]+3:tokens[s-1]+1;
}
// One query packet: 4 header words, 16 packed state words, predecessor token, one dirty-word mask (words that changed against the previous generated packet).
uint[] Data(int step)
{
    var data=new uint[22];data[3]=tokens[step];uint mask=0;
    for(int w=0;w<16;w++)
    {
        uint current=0,previous=0;
        for(int j=0;j<4;j++){current|=(uint)script[step][w*4+j]<<(j*8);previous|=(uint)script[step-1][w*4+j]<<(j*8);}
        data[4+w]=current;if(current!=previous)mask|=1u<<w;
    }
    data[20]=tokens[step]-1;data[21]=mask;return data;
}
var kindMaterial=new Material[3];
Assembly baselineAssembly=null,currentAssembly=null;
MeshRenderer NewCube(string name,Transform parent,Vector3 at,int kind)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name=name;go.layer=31;
    if(parent!=null)go.transform.SetParent(parent,false);else go.transform.position=at;
    var renderer=go.GetComponent<MeshRenderer>();if(kindMaterial[kind]!=null)renderer.sharedMaterial=kindMaterial[kind];
    renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;return renderer;
}
// Lanes 0-7: two LODGroups of four (L0 = first two, L1 = last two). Lanes 8-63: standalone cubes. Kind = lane % 3 through the material.
(MeshRenderer[] cubes,LODGroup[] groups,Camera camera) BuildWorld(string tag)
{
    var cubes=new MeshRenderer[Lanes];var groups=new LODGroup[2];
    for(int g=0;g<2;g++)
    {
        var root=new GameObject("RefactorEquivalence "+tag+" group "+g);objects.Add(root);root.layer=31;root.transform.position=new Vector3(30000+g*100,10000,0);
        var group=root.AddComponent<LODGroup>();
        for(int m=0;m<4;m++){int lane=g*4+m;cubes[lane]=NewCube("RefactorEquivalence "+tag+" lane "+lane,root.transform,default(Vector3),lane%3);}
        group.SetLODs(new[]{new LOD(.5f,new Renderer[]{cubes[g*4],cubes[g*4+1]}),new LOD(.1f,new Renderer[]{cubes[g*4+2],cubes[g*4+3]})});
        group.RecalculateBounds();groups[g]=group;
    }
    for(int lane=8;lane<Lanes;lane++)cubes[lane]=NewCube("RefactorEquivalence "+tag+" lane "+lane,null,new Vector3(30000+lane*3,10000,100),lane%3);
    var cameraObject=new GameObject("RefactorEquivalence "+tag+" camera");objects.Add(cameraObject);
    var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;
    return (cubes,groups,camera);
}
// One complete run of both worlds. A mismatch is returned (so a negative control can expect it); every other failure throws.
(bool ok,int step,int lane,string field,string detail,int reuses) Run(string runName,bool flipControl,string changedSetting,object changedValue,Dictionary<string,long> stats)
{
    var common=new List<(string,object)>{("StableQueries",2),("CoverJitterCycle",false),("HideBudget",8),("OffscreenBehindHidesPerFrame",4),("DisableHiddenLodGroups",true),("OffscreenBehindHides",true)};
    var baseOverrides=common.ToArray();
    var currentOverrides=common.Select(p=>p.Item1==changedSetting?(p.Item1,changedValue):p).ToArray();
    object bEngine=null,cEngine=null;
    try
    {
        var bSettings=BaseSettings(baselineAssembly,baseOverrides);bEngine=BaseEngine(baselineAssembly,Lanes,bSettings);
        var cSettings=KitSettings(currentAssembly,currentOverrides);var cHost=KitHost(currentAssembly,null,"D");cEngine=KitEngine(currentAssembly,Lanes,cSettings,cHost,null);
        CurrentLayout(cEngine,Lanes);
        foreach(var (what,owner,intended,world) in new[]{("engine",bEngine,baselineAssembly,"baseline"),("settings",bSettings,baselineAssembly,"baseline"),("host",KitGet(bEngine,"_host"),baselineAssembly,"baseline"),("engine",cEngine,currentAssembly,"current"),("settings",cSettings,currentAssembly,"current"),("host",cHost,currentAssembly,"current"),("engine settings",KitSettingsOf(cEngine),currentAssembly,"current"),("engine host",KitHostOf(cEngine),currentAssembly,"current")})
            if(!ReferenceEquals(owner.GetType().Assembly,intended))throw new Exception("Refactor equivalence fixture: assembly isolation: "+world+" "+what+" belongs to "+owner.GetType().Assembly.FullName);
        var (bCubes,bGroups,bCamera)=BuildWorld(runName+" baseline");var (cCubes,cGroups,cCamera)=BuildWorld(runName+" current");
        // Lanes 0-7 (the LODGroup members) are static: appended before the registry is ready. Lanes 8-63 are dynamic and the only ones slot reuse touches.
        for(int lane=0;lane<Lanes;lane++)
        {
            bool isStatic=lane<8;
            int bSlot=isStatic?BaseRegisterStatic(bEngine,bCubes[lane]):BaseRegister(bEngine,bCubes[lane]);
            int cSlot=isStatic?CurrentRegisterStatic(cEngine,cCubes[lane]):KitAddCandidate(cEngine,cCubes[lane]);
            if(bSlot!=lane||cSlot!=lane)throw new Exception("Refactor equivalence fixture: registration order: lane "+lane+" got baseline slot "+bSlot+", current slot "+cSlot);
            if(BaseKind(bEngine,lane)!=lane%3||KitKind(cEngine,lane)!=lane%3)throw new Exception("Refactor equivalence fixture: kind setup: lane "+lane+" expected kind "+lane%3+", baseline "+BaseKind(bEngine,lane)+", current "+KitKind(cEngine,lane));
            if(BaseDynamic(bEngine,lane)==isStatic||(bool)KitCall(KitRegistry(cEngine),"IsDynamic",lane)==isStatic)throw new Exception("Refactor equivalence fixture: static setup: lane "+lane+" expected "+(isStatic?"static":"dynamic")+" in both worlds");
        }
        string Diff(out int lane,out string detail)
        {
            detail="";lane=-1;
            for(int l=0;l<Lanes;l++)
            {
                lane=l;var rb=BaseRenderer(bEngine,l);var rc=KitRenderer(cEngine,l);
                if(rb.enabled!=rc.enabled){detail="baseline="+rb.enabled+" current="+rc.enabled;return "enabled";}
                if(rb.forceRenderingOff!=rc.forceRenderingOff){detail="baseline="+rb.forceRenderingOff+" current="+rc.forceRenderingOff;return "forceRenderingOff";}
                if(rb.shadowCastingMode!=rc.shadowCastingMode){detail="baseline="+rb.shadowCastingMode+" current="+rc.shadowCastingMode;return "shadowCastingMode";}
            }
            lane=-1;
            for(int g=0;g<2;g++)if(bGroups[g].enabled!=cGroups[g].enabled){detail="baseline="+bGroups[g].enabled+" current="+cGroups[g].enabled;return "LODGroup["+g+"].enabled";}
            foreach(string name in new[]{"StateWrites","HideTransitions","RestoreTransitions","DisabledLodApplies","DisabledLodReleases","BehindQueuedTotal","BehindAppliedTotal","BehindRevealedTotal"})
            {
                long x=BaseStat(bEngine,name),y=CurrentStat(cEngine,name);
                if(x!=y){detail="baseline="+x+" current="+y;return name;}
            }
            var arrays=new[]{("Suppressed",BaseCounts(bEngine,"Suppressed"),KitSuppressed(cEngine)),("InFrustum",BaseCounts(bEngine,"InFrustum"),KitInFrustum(cEngine)),("AlreadyDisabled",BaseCounts(bEngine,"AlreadyDisabled"),KitAlreadyDisabled(cEngine))};
            foreach(var (name,x,y) in arrays)
                for(int k=0;k<3;k++)if(x[k]!=y[k]){detail="baseline="+x[k]+" current="+y[k];return name+"["+k+"]";}
            for(int l=0;l<Lanes;l++)
            {
                int x=BaseVersion(bEngine,l),y=KitVersion(cEngine,l);
                if(x!=y){lane=l;detail="baseline="+x+" current="+y;return "version";}
            }
            return null;
        }
        var pending=new List<(int due,MeshRenderer baseline,MeshRenderer current)>();
        int reuses=0,externalDisables=0,restoreAlls=0,otherCameras=0,lodDisables=0,lodReenables=0;var lodWas=new[]{true,true};
        // Coverage of the baseline world, observed through the per-step comparison state (a disable and re-enable inside one step is not seen).
        void Report()
        {
            if(stats==null)return;
            stats["hides"]=BaseStat(bEngine,"HideTransitions");stats["restores"]=BaseStat(bEngine,"RestoreTransitions");stats["stateWrites"]=BaseStat(bEngine,"StateWrites");
            stats["lodDisables"]=lodDisables;stats["lodReenables"]=lodReenables;stats["behindApplied"]=BaseStat(bEngine,"BehindAppliedTotal");stats["reuses"]=reuses;
            stats["externalDisables"]=externalDisables;stats["restoreAlls"]=restoreAlls;stats["otherCamera"]=otherCameras;
        }
        for(int step=1;step<=Steps;step++)
        {
            // Re-enable exactly the renderer objects disabled 30 steps ago, even if their lane was retired since.
            for(int i=pending.Count-1;i>=0;i--)
                if(pending[i].due==step){pending[i].baseline.enabled=true;pending[i].current.enabled=true;pending.RemoveAt(i);}
            if(step%75==0)
            {
                int target=step%64;var rb=BaseRenderer(bEngine,target);var rc=KitRenderer(cEngine,target);
                rb.enabled=false;rc.enabled=false;pending.Add((step+30,rb,rc));externalDisables++;
            }
            if(step%120==0){BaseRestoreAll(bEngine);KitRestoreAll(cEngine);restoreAlls++;}
            var data=Data(step);
            var bPacket=BasePacket(bEngine,(uint[])data.Clone(),tokens[step]);BaseStore(bEngine,bPacket,step%3);
            var cPacket=KitPacket(cEngine,(uint[])data.Clone(),tokens[step]);CurrentStore(cEngine,cPacket,step%3);
            if(step%40==20)
            {
                // The packet above is in flight; retire and re-register the lane under it, then consume the pre-reuse packet.
                int victim=8+(step/40)%56;
                BaseRetire(bEngine,victim);KitRetire(cEngine,victim);
                var bFresh=NewCube("RefactorEquivalence "+runName+" baseline reuse "+step,null,new Vector3(30000+victim*3,10000,200),victim%3);
                var cFresh=NewCube("RefactorEquivalence "+runName+" current reuse "+step,null,new Vector3(30000+victim*3,10000,200),victim%3);
                int bSlot=BaseRegister(bEngine,bFresh),cSlot=KitAddCandidate(cEngine,cFresh);
                if(bSlot!=victim||cSlot!=victim)throw new Exception("Refactor equivalence fixture: slot reuse not exercised (step "+step+", lane "+victim+", baseline slot "+bSlot+", current slot "+cSlot+")");
                reuses++;
            }
            BaseAgeLodGroups(bEngine);CurrentAgeLodGroups(cEngine);
            BaseConsumePacket(bEngine,bPacket);KitConsumePacket(cEngine,cPacket);
            if(step%200==0){BasePreCull(bEngine,bCamera);KitCall(cEngine,"PreCull",cCamera);otherCameras++;}
            if(flipControl&&step==10){var victim=KitRenderer(cEngine,5);victim.forceRenderingOff=!victim.forceRenderingOff;}
            string field=Diff(out int mismatchLane,out string detail);
            if(field!=null){Report();return (false,step,mismatchLane,field,detail,reuses);}
            for(int g=0;g<2;g++)
            {
                bool enabledNow=bGroups[g].enabled;
                if(lodWas[g]&&!enabledNow)lodDisables++;else if(!lodWas[g]&&enabledNow)lodReenables++;
                lodWas[g]=enabledNow;
            }
        }
        Report();return (true,Steps,-1,null,"",reuses);
    }
    finally
    {
        if(bEngine!=null)BaseRestoreAll(bEngine);
        if(cEngine!=null)KitRestoreAll(cEngine);
    }
}
// One-shot guard against re-entry while this invocation runs (a retried request); cleared in finally so a rerun on unchanged DLLs stays possible.
AppDomain.CurrentDomain.SetData(key,"running");
try
{
    foreach(var pair in new[]{(1,"Nature/SpeedTree"),(2,"Global Fog/Transparent Reflective Specular")})
    {
        var shader=Shader.Find(pair.Item2)??throw new Exception("Refactor equivalence fixture: kind round-robin needs shader '"+pair.Item2+"'");
        kindMaterial[pair.Item1]=new Material(shader);objects.Add(kindMaterial[pair.Item1]);
    }
    // Baseline identity: the receipt is the frozen reference; an omitted -Baseline makes @@BASELINE_DLL@@ the current DLL, which the hash comparison rejects.
    const string receiptPath="@@REPO@@/artifacts/baseline/aac2d6a/receipt.txt";
    if(!System.IO.File.Exists(receiptPath))throw new Exception("Refactor equivalence fixture: baseline receipt missing");
    string receiptCommit=null,receiptHash=null;
    foreach(string line in System.IO.File.ReadAllLines(receiptPath))
    {
        var text=line.Trim();
        if(text.StartsWith("commit="))receiptCommit=text.Substring(7);else if(text.StartsWith("sha256="))receiptHash=text.Substring(7).ToLowerInvariant();
    }
    if(receiptCommit!="aac2d6a"||receiptHash==null||receiptHash.Length!=64)throw new Exception("Refactor equivalence fixture: baseline receipt malformed (expected commit=aac2d6a and sha256=<64 hex>)");
    var baselineBytes=System.IO.File.ReadAllBytes("@@BASELINE_DLL@@");var currentBytes=System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll");
    string baselineHash=Sha(baselineBytes),currentHash=Sha(currentBytes);
    if(baselineHash!=receiptHash)throw new Exception("Refactor equivalence fixture: baseline DLL does not match frozen receipt");
    baselineAssembly=Assembly.Load(baselineBytes);currentAssembly=Assembly.Load(currentBytes);
    if(baselineHash!=currentHash&&ReferenceEquals(baselineAssembly,currentAssembly))throw new Exception("Refactor equivalence fixture: assembly isolation: the differing baseline and current DLLs resolved to one loaded assembly");
    // Contracts that must stay byte-identical: persisted settings, metrics CSV header, benchmark CSV header.
    var baselineSettings=ConfigSet(KitGet(BaseSettings(baselineAssembly,new (string,object)[0]),"Config"));var currentSettings=ConfigSet(CurrentConfig(KitSettings(currentAssembly)));
    var baselineOnly=baselineSettings.Except(currentSettings).ToList();var currentOnly=currentSettings.Except(baselineSettings).ToList();
    Check(baselineOnly.Count==0&&currentOnly.Count==0,"settings contract differs (section|key|type|default|description): only in baseline "+baselineOnly.Count+(baselineOnly.Count>0?" e.g. "+baselineOnly[0]:"")+"; only in current "+currentOnly.Count+(currentOnly.Count>0?" e.g. "+currentOnly[0]:""));
    Check(baselineSettings.Count>0&&baselineSettings.Count==currentSettings.Count,"settings contract entry count baseline "+baselineSettings.Count+" current "+currentSettings.Count);
    string baselineMetrics=(string)KitStatic(baselineAssembly.GetType("FuckThisCulling.Diagnostics.RuntimeMetrics",true),"CsvHeader"),currentMetrics=(string)KitStatic(currentAssembly.GetType("FuckThisCulling.Diagnostics.RuntimeMetrics",true),"CsvHeader");
    Check(baselineMetrics==currentMetrics,"RuntimeMetrics.CsvHeader differs: "+FirstDifference(baselineMetrics,currentMetrics));
    string baselineBenchmark=BenchmarkHeader(baselineAssembly),currentBenchmark=BenchmarkHeader(currentAssembly);
    Check(baselineBenchmark.Length>0&&baselineBenchmark==currentBenchmark,"Benchmark CSV header differs: "+FirstDifference(baselineBenchmark,currentBenchmark));
    var stats=new Dictionary<string,long>();
    var main=Run("main",false,null,null,stats);
    if(!main.ok)throw new Exception("Refactor equivalence fixture: mismatch at step "+main.step+" lane "+main.lane+" field "+main.field+" ("+main.detail+")");
    Check(main.reuses==15,"slot reuse ran "+main.reuses+" times, expected 15");
    Check(stats["hides"]>0&&stats["restores"]>0&&stats["stateWrites"]>0,"script never exercised ownership (hides "+stats["hides"]+", restores "+stats["restores"]+", writes "+stats["stateWrites"]+")");
    Check(stats["lodDisables"]>=1&&stats["lodReenables"]>=1,"lod path not exercised (LODGroup disables "+stats["lodDisables"]+", re-enables "+stats["lodReenables"]+" observed in the baseline world)");
    Check(stats["behindApplied"]>0,"behind path not exercised (BehindAppliedTotal "+stats["behindApplied"]+" in the baseline world)");
    var controlA=Run("control a",true,null,null,null);
    if(controlA.ok||controlA.step!=10||controlA.lane!=5||controlA.field!="forceRenderingOff")throw new Exception("Refactor equivalence fixture: negative control (a) did not trip at step 10 lane 5 field forceRenderingOff (ok="+controlA.ok+" step="+controlA.step+" lane="+controlA.lane+" field="+controlA.field+")");
    var controlB=Run("control b",false,ControlSetting,ControlValue,null);
    if(controlB.ok)throw new Exception("Refactor equivalence fixture: negative control (b) "+ControlSetting+"="+ControlValue+" produced no mismatch in "+Steps+" steps; switch the control to HideBudget=1");
    var result="REFACTOR_EQUIVALENCE_PASS steps="+Steps+" lanes="+Lanes+" reuses="+main.reuses+" controls=2 identical="+(baselineHash==currentHash?1:0)+" baseline="+baselineHash.Substring(0,8)+" current="+currentHash.Substring(0,8);
    var coverage="coverage hides="+stats["hides"]+" restores="+stats["restores"]+" stateWrites="+stats["stateWrites"]+" lodDisables="+stats["lodDisables"]+" lodReenables="+stats["lodReenables"]+" behindApplied="+stats["behindApplied"]+" reuses="+stats["reuses"]+" externalDisables="+stats["externalDisables"]+" restoreAlls="+stats["restoreAlls"]+" otherCamera="+stats["otherCamera"];
    System.IO.File.WriteAllText("@@OUT@@/refactor-equivalence.txt",result+"\n"+coverage+"\ncontrolB="+ControlSetting+"="+ControlValue+" tripped at step "+controlB.step+" lane "+controlB.lane+" field "+controlB.field+"\nchecks="+checks);
    return result;
}
finally
{
    AppDomain.CurrentDomain.SetData(key,null);
    foreach(var created in objects)if(created!=null)UnityEngine.Object.DestroyImmediate(created);
}
