// Paused, CPU-only checks of the built runtime with real MeshRenderer native flags.
// Injects the gate's post-discovery ShadowGroups/snapshot; does not exercise PC discovery or worker draining.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags staticFlags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.FlattenHierarchy;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=assembly.GetType("FuckThisCulling.Plugin",true);var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
var entryType=et.GetNestedType("Entry",BindingFlags.NonPublic);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
object Call(object o,string n,params object[] args)
{
    try{return o.GetType().GetMethod(n,flags).Invoke(o,args);}
    catch(TargetInvocationException ex){throw new Exception("Shadow policy runtime method "+n+" failed",ex.InnerException??ex);}
}
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
var layout=Activator.CreateInstance(gt.GetNestedType("Layout",BindingFlags.NonPublic),true);
var worker=((FieldInfo)Get(layout,"Threads")).DeclaringType;var switcher=((FieldInfo)Get(layout,"SwitcherRenderers")).DeclaringType;
object StaticValue(Type t,string n)=>t.GetField(n,staticFlags)?.GetValue(null)??t.GetProperty(n,staticFlags)?.GetValue(null)??throw new Exception("Missing static flag "+t.FullName+"."+n);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Shadow policy fixture: "+why);}
var objects=new List<GameObject>();var gates=new List<object>();var engines=new List<object>();
MeshRenderer Cube(string name)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name="HiZ shadow fixture "+name;go.transform.position=new Vector3(30000,10000,0);
    return go.GetComponent<MeshRenderer>();
}
object Gate()
{
    var gate=Activator.CreateInstance(gt,true);gates.Add(gate);
    var snapshot=Activator.CreateInstance(gt.GetNestedType("Snapshot",BindingFlags.NonPublic),true);
    Set(snapshot,"WorkerDisabled",StaticValue(worker,"disableWorkThread"));Set(snapshot,"SwitchersAllowed",StaticValue(switcher,"AllowRuntimeUpdate"));Set(gate,"_snapshot",snapshot);return gate;
}
void Snapshot(object gate,MeshRenderer r,bool enabled,bool forced,bool startup=false)
{
    r.enabled=enabled;r.forceRenderingOff=forced;
    var saved=Activator.CreateInstance(gt.GetNestedType("Flags",BindingFlags.NonPublic));Set(saved,"Enabled",enabled);Set(saved,"Forced",forced);
    ((System.Collections.IDictionary)Get(Get(gate,"_snapshot"),"Renderers")).Add(r,saved);
    if(startup)((HashSet<Renderer>)Get(gate,"_startupHidden")).Add(r);
}
object Engine(object gate,bool preserve,float threshold)
{
    var host=Empty(ht);Set(host,"KeepShadows",Config(preserve));Set(host,"PreservedShadowMinDiameter",Config(threshold));
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(host,n,Config(true));
    Set(host,"BoundsScale",Config(1.05f));Set(host,"BoundsPadding",Config(.75f));
    Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode",true),"D"));
    var engine=Empty(et);Set(engine,"_host",host);Set(engine,"_pc",gate);engines.Add(engine);
    // Match CoverageGeometryFixture's initialized registry dependencies without constructing GPU state.
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_coverageAuditEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"_mask",-1);Set(engine,"_registryReady",true);Set(engine,"_generation",1);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);
    Set(engine,"_boxes",Array.CreateInstance(boxType,32));Set(engine,"_applyQueue",new int[32]);Set(engine,"_slots",Array.CreateInstance(et.GetNestedType("Slot",BindingFlags.NonPublic),3));
    Set(engine,"_deltaCache",Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache",true),flags,null,new object[]{32},null));
    Call(engine,"CaptureShadowPolicy");Check((float)Get(engine,"_preservedShadowMinDiameter")==threshold,"D captures configured diameter threshold");return engine;
}
int Entry(object engine,MeshRenderer r,bool startup=false)
{
    var list=(System.Collections.IList)Get(engine,"_entries");int index=list.Count;
    var entry=Activator.CreateInstance(entryType,true);Set(entry,"renderer",r);Set(entry,"rawBounds",r.bounds);Set(entry,"startupCandidate",startup);list.Add(entry);
    ((System.Collections.IDictionary)Get(engine,"_rendererIndex")).Add(r,index);
    var box=Activator.CreateInstance(boxType);Set(box,"valid",1u);Set(box,"center",r.bounds.center);Set(box,"extent",r.bounds.extents+Vector3.one*100f);((Array)Get(engine,"_boxes")).SetValue(box,index);
    return index;
}
object Group(object gate,MeshRenderer[] details,params MeshRenderer[] shadows)
{
    var group=Activator.CreateInstance(gt.GetNestedType("ShadowLodGroup",BindingFlags.NonPublic),true);
    foreach(var r in details)((HashSet<Renderer>)Get(group,"Details")).Add(r);
    foreach(var r in shadows){((HashSet<Renderer>)Get(group,"Shadows")).Add(r);((HashSet<Renderer>)Get(gate,"ShadowLods")).Add(r);}
    ((System.Collections.IList)Get(gate,"ShadowGroups")).Add(group);return group;
}
bool Drawn(MeshRenderer r)=>r.enabled&&!r.forceRenderingOff;
// PC shadow LODs are suppressed via enabled=false unless another writer owns enabled; forceRenderingOff is then the fallback.
bool Off(MeshRenderer r)=>!r.enabled&&!r.forceRenderingOff;
bool Forced(MeshRenderer r)=>r.enabled&&r.forceRenderingOff;
object LodState(object engineGroup)=>((Array)Get(engineGroup,"shadows")).GetValue(0);
bool OwnedBy(object state)=>(bool)Get(state,"disabledByUs");
void Hidden(object engine,int index,bool shadows,string label)
{
    var entry=((System.Collections.IList)Get(engine,"_entries"))[index];var r=(MeshRenderer)Get(entry,"renderer");
    Check((bool)Get(entry,"owned"),label+" owned");
    Check(r.enabled&&(shadows?!r.forceRenderingOff&&r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly:r.forceRenderingOff&&r.shadowCastingMode==(UnityEngine.Rendering.ShadowCastingMode)Get(entry,"oldShadow")),label+" native hide policy");
}
void Repeat(object engine,int index,bool hide,string label)
{
    long writes=(long)Get(engine,"ShadowLodWrites"),all=(long)Get(engine,"StateWrites");Call(engine,hide?"Hide":"Restore",index);
    Check((long)Get(engine,"ShadowLodWrites")==writes&&(long)Get(engine,"StateWrites")==all,label+" repeated transition has no writes");
}
int Register(object engine,MeshRenderer r)
{
    Call(engine,"AddCandidate",r,r.GetComponent<MeshFilter>(),r.sharedMaterials);
    return ((Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex"))[r];
}
object LinkedGroup(object engine,MeshRenderer r)=>((System.Collections.IList)((System.Collections.IDictionary)Get(engine,"_shadowRendererGroups"))[r])[0];
void Counts(object group,int linked,int visible,int preserved,string label)
{
    Check((int)Get(group,"linked")==linked&&(int)Get(group,"visible")==visible&&(int)Get(group,"preservedSizes")==preserved,label+" exact linked/visible/preservedSizes");
}
object Admit(object engine,int index)
{
    // Model a retained matching proof; registry invalidation must revoke both admission and its packet.
    var entry=((System.Collections.IList)Get(engine,"_entries"))[index];Set(entry,"admitted",true);Set(entry,"occludedSamples",3);Set(entry,"lastState",(byte)1);Call(engine,"AddDesired",index);
    var slot=Activator.CreateInstance(et.GetNestedType("Slot",BindingFlags.NonPublic),true);Set(slot,"coverageRecorded",true);
    var versions=new int[32];versions[index]=(int)Get(entry,"version");Set(slot,"entryVersions",versions);((Array)Get(engine,"_slots")).SetValue(slot,0);return slot;
}
try
{
    // Equality uses the same exact raw bounds diameter as the production comparison.
    foreach(var original in new[]{UnityEngine.Rendering.ShadowCastingMode.On,UnityEngine.Rendering.ShadowCastingMode.TwoSided})
    foreach(int policy in new[]{0,1,2,3})
    {
        var gate=Gate();var r=Cube("threshold "+original+"/"+policy);r.shadowCastingMode=original;Snapshot(gate,r,true,false);
        float diameter=r.bounds.extents.magnitude*2f;float threshold=policy==0?0:policy==1?diameter+.5f:policy==2?diameter:diameter-.5f;
        var engine=Engine(gate,true,threshold);int i=Entry(engine,r);bool shadows=policy!=1;
        var padded=(Vector3)Get(((Array)Get(engine,"_boxes")).GetValue(i),"extent");
        Check(padded.magnitude*2f>threshold&&((Bounds)Get(((System.Collections.IList)Get(engine,"_entries"))[i],"rawBounds")).extents.magnitude*2f==diameter,"unpadded raw diameter differs from oversized padded box");
        Call(engine,"Hide",i);Hidden(engine,i,shadows,"ordinary policy "+policy);Repeat(engine,i,true,"ordinary hide");
        Call(engine,"RestoreAll");Check(Drawn(r)&&r.shadowCastingMode==original,"RestoreAll restores exact ordinary flags and shadow mode");Repeat(engine,i,false,"ordinary restore");
        Call(gate,"Restore");Check(Drawn(r)&&r.shadowCastingMode==original,"gate exit preserves exact ordinary flags");
    }
    foreach(int policy in new[]{0,1,2})foreach(int native in new[]{1,2,3})
    {
        var gate=Gate();var r=Cube("startup "+policy+"/"+native);r.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.TwoSided;
        bool enabled=(native&1)==0,forced=(native&2)!=0;Snapshot(gate,r,enabled,forced,true);
        float diameter=r.bounds.extents.magnitude*2f;var engine=Engine(gate,true,policy==0?0:policy==1?diameter+.5f:diameter);int i=Entry(engine,r,true);
        Call(engine,"SeedStartupVisibility",i);bool preserve=policy!=1;
        if(preserve)Hidden(engine,i,true,"startup preserved policy "+policy);
        else Check((bool)Get(((System.Collections.IList)Get(engine,"_entries"))[i],"owned")&&r.forceRenderingOff&&r.enabled==enabled&&r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided,"startup small caster force-hidden without changing original mode");
        long writes=(long)Get(engine,"StateWrites");Call(engine,"SeedStartupVisibility",i);Check((long)Get(engine,"StateWrites")==writes,"startup duplicate is a no-op");
        Call(engine,"RestoreAll");Check(Drawn(r)&&r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided,"startup RestoreAll reveals baseline and restores shadow mode");
        Call(gate,"Restore");Check(r.enabled==enabled&&r.forceRenderingOff==forced&&r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided,"startup gate exit restores exact inherited flags");
    }
    // Default preserves LODs even after all details hide, including every inherited native flag combination.
    foreach(int native in new[]{0,1,2,3})
    {
        var gate=Gate();var detail=Cube("default detail");var lod=Cube("default LOD "+native);lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
        bool enabled=(native&1)==0,forced=(native&2)!=0;Snapshot(gate,lod,enabled,forced);var engine=Engine(gate,true,0);int i=Entry(engine,detail);var group=Group(gate,new[]{detail},lod);
        Call(engine,"InitializeShadowLods");Check(Drawn(lod)&&!(bool)Get(group,"Suppressed"),"default initializes inherited disabled/forced LOD as drawn");
        Call(engine,"Hide",i);Check(Drawn(lod)&&!(bool)Get(group,"Suppressed"),"default keeps LOD drawn with all details suppressed");Repeat(engine,i,true,"default LOD hide");
        Call(engine,"RestoreAll");Check(Drawn(lod)&&lod.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"default RestoreAll draws LOD without changing shadow mode");
        Call(gate,"Restore");Check(lod.enabled==enabled&&lod.forceRenderingOff==forced,"default gate restores exact LOD native flags");
    }
    {
        var gate=Gate();var a=Cube("all-linked A");var b=Cube("all-linked B");var lod=Cube("all-linked LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,false,true);
        var engine=Engine(gate,false,0);int ai=Entry(engine,a),bi=Entry(engine,b);var group=Group(gate,new[]{a,b},lod);Call(engine,"InitializeShadowLods");
        Check(Drawn(lod),"KeepShadows false starts drawn while details visible");long initial=(long)Get(engine,"ShadowLodWrites");
        Call(engine,"Hide",ai);Check(Drawn(lod)&&!(bool)Get(group,"Suppressed")&&(long)Get(engine,"ShadowLodWrites")==initial,"one linked hide cannot suppress LOD");Repeat(engine,ai,true,"partial linked hide");
        Call(engine,"Hide",bi);Check(Off(lod)&&(bool)Get(group,"Suppressed"),"all linked details suppress LOD via enabled=false without forceRenderingOff");Repeat(engine,bi,true,"all linked hide");
        Call(engine,"Restore",ai);Check(Drawn(lod)&&!(bool)Get(group,"Suppressed"),"any linked restore immediately reveals LOD");Repeat(engine,ai,false,"linked reveal");
        Call(engine,"Hide",ai);Check(Off(lod),"re-suppress LOD before RestoreAll");Call(engine,"RestoreAll");Check(Drawn(lod)&&(int)Get(engine,"ShadowLodsSuppressed")==0,"RestoreAll re-enables all linked LODs");
        Call(gate,"Restore");Check(!lod.enabled&&lod.forceRenderingOff,"gate exit restores disabled forced LOD exactly after RestoreAll");
    }
    {
        var gate=Gate();var a=Cube("shared A");var b=Cube("shared B");var lod=Cube("shared LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,true,false);
        var engine=Engine(gate,false,0);int ai=Entry(engine,a),bi=Entry(engine,b);var ga=Group(gate,new[]{a},lod);var gb=Group(gate,new[]{b},lod);Call(engine,"InitializeShadowLods");
        long initial=(long)Get(engine,"ShadowLodWrites");Call(engine,"Hide",ai);Check(Drawn(lod)&&(bool)Get(ga,"Suppressed")&&!(bool)Get(gb,"Suppressed")&&(long)Get(engine,"ShadowLodWrites")==initial,"shared LOD draws for second group without transient writes");
        Call(engine,"Hide",bi);Check(Off(lod)&&(int)Get(engine,"ShadowLodsSuppressed")==1,"shared LOD suppresses only when both groups suppress");Repeat(engine,bi,true,"shared suppression");
        Call(engine,"Restore",ai);Check(Drawn(lod),"shared LOD reveals when first group wants it");Call(engine,"Hide",ai);Call(engine,"Restore",bi);Check(Drawn(lod),"shared LOD reveals when second group wants it");
        Call(engine,"RestoreAll");Call(gate,"Restore");Check(Drawn(lod),"shared LOD exact original flags restored");
    }
    {
        var gate=Gate();var unregistered=Cube("unregistered detail");var lod=Cube("unlinked LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,false,true);
        var engine=Engine(gate,false,0);var group=Group(gate,new[]{unregistered},lod);Call(engine,"InitializeShadowLods");
        Check(Drawn(lod)&&!(bool)Get(group,"Suppressed"),"group with no D-registered linked entries stays drawn");Call(engine,"RestoreAll");Call(gate,"Restore");Check(!lod.enabled&&lod.forceRenderingOff,"unlinked LOD exact original flags restored");
    }
    // Largest linked unpadded diameter governs group preservation, with equality preserved.
    foreach(int policy in new[]{0,1,2})
    {
        var gate=Gate();var small=Cube("size small");small.transform.localScale=Vector3.one*.25f;var large=Cube("size large");var lod=Cube("size LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,true,false);
        float diameter=large.bounds.extents.magnitude*2f;float threshold=policy==0?diameter+.5f:policy==1?diameter:diameter-.5f;
        var engine=Engine(gate,true,threshold);int si=Entry(engine,small),li=Entry(engine,large);var group=Group(gate,new[]{small,large},lod);Call(engine,"InitializeShadowLods");
        Call(engine,"Hide",si);Check(Drawn(lod),"small hidden detail alone keeps size-group LOD drawn");Call(engine,"Hide",li);
        Check((policy==0?Off(lod):Drawn(lod))&&(bool)Get(group,"Suppressed")== (policy==0),"size-group uses largest raw diameter including exact threshold boundary");
        Call(engine,"RestoreAll");Check(Drawn(lod),"size group RestoreAll draws LOD");Call(gate,"Restore");
    }
    {
        var gate=Gate();var detail=Cube("destroy detail");var lod=Cube("destroy LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,false,false);
        var engine=Engine(gate,false,0);int i=Entry(engine,detail);Group(gate,new[]{detail},lod);Call(engine,"InitializeShadowLods");Object.DestroyImmediate(lod.gameObject);
        long writes=(long)Get(engine,"ShadowLodWrites");Call(engine,"Hide",i);Call(engine,"RestoreAll");Call(gate,"Restore");
        Check((long)Get(engine,"ShadowLodWrites")==writes,"destroyed LOD hide/reveal/gate restore does not throw or write");
    }
    // Retire a hidden real registry entry, then replace it with the same renderer.
    // Both policies must retain renderer-to-group membership without a phantom visible detail.
    foreach(bool preserve in new[]{false,true})
    {
        var gate=Gate();var a=Cube("retire/readd A "+preserve);var b=Cube("retire/readd B "+preserve);var lod=Cube("retire/readd LOD "+preserve);
        a.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.TwoSided;b.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
        Snapshot(gate,a,true,false);Snapshot(gate,b,true,false);Snapshot(gate,lod,false,true);
        float threshold=preserve?a.bounds.extents.magnitude*2f+.5f:0f;var engine=Engine(gate,preserve,threshold);
        int ai=Register(engine,a),bi=Register(engine,b);var source=Group(gate,new[]{a,b},lod);Call(engine,"InitializeShadowLods");var group=LinkedGroup(engine,a);
        var membership=((System.Collections.IDictionary)Get(engine,"_shadowRendererGroups"))[a];int sizes=preserve?0:2;
        Counts(group,2,2,sizes,"retire/readd initial");Check(ReferenceEquals(group,LinkedGroup(engine,b))&&Drawn(lod),"both real candidates link to the same drawn group");
        Call(engine,"Hide",ai);Hidden(engine,ai,false,"retire/readd first hidden");Counts(group,2,1,sizes,"retire/readd partial hide");
        Call(engine,"Hide",bi);Hidden(engine,bi,false,"retire/readd second hidden");Counts(group,2,0,sizes,"retire/readd all hidden");
        Check(Off(lod)&&(bool)Get(source,"Suppressed")&&(int)Get(engine,"ShadowLodsSuppressed")==1&&OwnedBy(LodState(group)),"retire/readd all-linked suppression before retirement disables LOD and records disabledByUs");
        var old=((System.Collections.IList)Get(engine,"_entries"))[ai];var packet=Admit(engine,ai);int version=(int)Get(old,"version");long writes=(long)Get(engine,"ShadowLodWrites"),restores=(long)Get(engine,"RestoreTransitions");
        Call(engine,"RetireEntry",ai);
        Counts(group,1,0,preserve?0:1,"hidden retirement removes restored visibility and size");
        Check((bool)Get(old,"retired")&&!(bool)Get(old,"owned")&&Get(old,"shadowGroups")==null&&Drawn(a)&&a.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided,"retirement releases native flags and detaches old entry");
        Check((int)Get(old,"version")==version+1&&!(bool)Get(old,"admitted")&&!(bool)Get(old,"desired")&&(int)Get(old,"occludedSamples")==0&&((HashSet<int>)Get(packet,"invalidatedEntries")).Contains(ai),"retirement revokes old admission and retained packet");
        Check(!((System.Collections.IDictionary)Get(engine,"_rendererIndex")).Contains(a)&&ReferenceEquals(membership,((System.Collections.IDictionary)Get(engine,"_shadowRendererGroups"))[a]),"retirement removes registry index but retains renderer-group mapping");
        Check(Off(lod)&&(bool)Get(source,"Suppressed")&&(int)Get(engine,"ShadowLodsSuppressed")==1&&(long)Get(engine,"ShadowLodWrites")==writes+2&&(long)Get(engine,"RestoreTransitions")==restores+1,"retirement restores then detaches with no phantom visible detail");
        writes=(long)Get(engine,"ShadowLodWrites");long allWrites=(long)Get(engine,"StateWrites");Call(engine,"RetireEntry",ai);
        Counts(group,1,0,preserve?0:1,"duplicate retirement");
        Check((int)Get(old,"version")==version+1&&(long)Get(engine,"ShadowLodWrites")==writes&&(long)Get(engine,"StateWrites")==allWrites&&(long)Get(engine,"RestoreTransitions")==restores+1,"duplicate retirement changes no version, flags or transitions");
        int replacementIndex=Register(engine,a);var replacement=((System.Collections.IList)Get(engine,"_entries"))[replacementIndex];
        Check(replacementIndex==ai&&!ReferenceEquals(old,replacement)&&(int)Get(replacement,"version")>(int)Get(old,"version")&&(int)Get(replacement,"incarnation")>(int)Get(old,"incarnation")&&!(bool)Get(replacement,"admitted"),"AddCandidate reuses slot with a replacement incarnation and no admission");
        Check(ReferenceEquals(Get(replacement,"shadowGroups"),membership)&&ReferenceEquals(group,LinkedGroup(engine,a)),"AddCandidate attaches replacement through persistent renderer mapping");
        Counts(group,2,1,sizes,"replacement is one visible link, not a phantom");
        Check(Drawn(lod)&&!(bool)Get(source,"Suppressed")&&(int)Get(engine,"ShadowLodsSuppressed")==0&&!OwnedBy(LodState(group))&&(long)Get(engine,"ShadowLodWrites")==writes+1,"visible replacement immediately reveals LOD once");
        writes=(long)Get(engine,"ShadowLodWrites");Call(engine,"AddCandidate",a,a.GetComponent<MeshFilter>(),a.sharedMaterials);Counts(group,2,1,sizes,"duplicate AddCandidate");
        Check((long)Get(engine,"ShadowLodWrites")==writes&&((System.Collections.IList)Get(engine,"_entries")).Count==2,"duplicate AddCandidate adds no link or LOD write");
        Call(engine,"Hide",replacementIndex);Hidden(engine,replacementIndex,false,"replacement hidden");Counts(group,2,0,sizes,"replacement all-linked suppression");
        Check(Off(lod)&&(bool)Get(source,"Suppressed")&&(int)Get(engine,"ShadowLodsSuppressed")==1&&(long)Get(engine,"ShadowLodWrites")==writes+1,"replacement suppresses all-linked LOD under selected policy");Repeat(engine,replacementIndex,true,"replacement hide");
        Call(engine,"Restore",bi);Counts(group,2,1,sizes,"remaining detail restore");Check(Drawn(lod),"remaining detail restore reveals replacement group");Repeat(engine,bi,false,"remaining detail restore");
        Call(engine,"RestoreAll");Counts(group,2,2,sizes,"replacement RestoreAll has exactly two visible links");Check(Drawn(a)&&Drawn(b)&&Drawn(lod)&&a.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided&&b.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On,"replacement RestoreAll restores native detail modes");
        Call(gate,"Restore");Check(Drawn(a)&&Drawn(b)&&!lod.enabled&&lod.forceRenderingOff&&lod.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"replacement gate exit restores exact saved native flags");
    }
    // Cross the captured threshold in either direction while ownership is active.
    foreach(bool growing in new[]{true,false})
    {
        var gate=Gate();var detail=Cube("threshold crossing "+growing);detail.transform.localScale=Vector3.one*(growing ? .25f : 1f);detail.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.TwoSided;
        var lod=Cube("threshold crossing LOD "+growing);lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,detail,true,false);Snapshot(gate,lod,false,true);
        var engine=Engine(gate,true,1f);int i=Register(engine,detail);var source=Group(gate,new[]{detail},lod);Call(engine,"InitializeShadowLods");var group=LinkedGroup(engine,detail);var entry=((System.Collections.IList)Get(engine,"_entries"))[i];
        Call(engine,"Hide",i);Hidden(engine,i,!growing,"crossing before resize");Counts(group,1,0,growing?0:1,"crossing before resize");
        Check((bool)Get(source,"Suppressed")==growing&&(growing?Off(lod):Drawn(lod)),"crossing starts in correct LOD policy");
        var packet=Admit(engine,i);int version=(int)Get(entry,"version");long writes=(long)Get(engine,"ShadowLodWrites"),restores=(long)Get(engine,"RestoreTransitions"),invalidations=(long)Get(engine,"CoverageInvalidations"),coverageRestores=(long)Get(engine,"CoverageRestorations");
        detail.transform.localScale=Vector3.one*(growing?1f:.25f);var resized=detail.bounds;Call(engine,"UpdateShadowBounds",i,resized,detail.localBounds,detail.isPartOfStaticBatch);
        Check(!(bool)Get(entry,"owned")&&Drawn(detail)&&detail.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided&&((List<int>)Get(engine,"_owned")).Count==0,"threshold crossing immediately releases native ownership");
        Check((int)Get(entry,"version")==version+1&&!(bool)Get(entry,"admitted")&&!(bool)Get(entry,"desired")&&(int)Get(entry,"occludedSamples")==0&&(byte)Get(entry,"lastState")==255&&((HashSet<int>)Get(packet,"invalidatedEntries")).Contains(i),"threshold crossing revokes admission, confirmation and retained old-version proof");
        Check(((Bounds)Get(entry,"rawBounds")).Equals(resized)&&(bool)Get(entry,"shadowPreservedSize")==growing,"threshold crossing stores current raw bounds and size policy");
        Counts(group,1,1,growing?1:0,"threshold crossing restored visible count");
        Check(Drawn(lod)&&!(bool)Get(source,"Suppressed")&&(int)Get(engine,"ShadowLodsSuppressed")==0&&(long)Get(engine,"ShadowLodWrites")==writes+(growing?1:0),"threshold crossing reveals only when needed without transient LOD writes");
        Check((long)Get(engine,"RestoreTransitions")==restores+1&&(long)Get(engine,"CoverageInvalidations")==invalidations+1&&(long)Get(engine,"CoverageRestorations")==coverageRestores+1,"threshold crossing performs exactly one restore and proof invalidation");
        writes=(long)Get(engine,"ShadowLodWrites");long allWrites=(long)Get(engine,"StateWrites");Call(engine,"UpdateShadowBounds",i,resized,detail.localBounds,detail.isPartOfStaticBatch);
        Counts(group,1,1,growing?1:0,"duplicate threshold bounds");
        Check((int)Get(entry,"version")==version+1&&(long)Get(engine,"StateWrites")==allWrites&&(long)Get(engine,"ShadowLodWrites")==writes&&(long)Get(engine,"RestoreTransitions")==restores+1&&(long)Get(engine,"CoverageInvalidations")==invalidations+1,"duplicate bounds update has no restore, version change or writes");
        // Direct Hide here models the later fresh-proof transition; old admission remains revoked.
        Call(engine,"Hide",i);Hidden(engine,i,growing,"crossing subsequent hide");Counts(group,1,0,growing?1:0,"crossing subsequent hide");
        Check((growing?Drawn(lod):Off(lod))&&(bool)Get(source,"Suppressed")==!growing&&(long)Get(engine,"ShadowLodWrites")==writes+(growing?0:1)&&!(bool)Get(entry,"admitted"),"subsequent hide uses new size policy, not stale admission");Repeat(engine,i,true,"crossing subsequent hide");
        Call(engine,"RestoreAll");Counts(group,1,1,growing?1:0,"crossing RestoreAll");Check(Drawn(detail)&&detail.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided&&Drawn(lod),"crossing RestoreAll restores native modes");Repeat(engine,i,false,"crossing restored");
        Call(gate,"Restore");Check(Drawn(detail)&&!lod.enabled&&lod.forceRenderingOff&&lod.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"crossing gate restores exact native flags");
    }
    {
        var gate=Gate();var detail=Cube("zero threshold resize");detail.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;var lod=Cube("zero threshold resize LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
        Snapshot(gate,detail,true,false);Snapshot(gate,lod,false,true);var engine=Engine(gate,true,0);int i=Register(engine,detail);var source=Group(gate,new[]{detail},lod);Call(engine,"InitializeShadowLods");var group=LinkedGroup(engine,detail);var entry=((System.Collections.IList)Get(engine,"_entries"))[i];
        Call(engine,"Hide",i);var packet=Admit(engine,i);int version=(int)Get(entry,"version");long writes=(long)Get(engine,"ShadowLodWrites"),allWrites=(long)Get(engine,"StateWrites"),restores=(long)Get(engine,"RestoreTransitions"),invalidations=(long)Get(engine,"CoverageInvalidations");
        detail.transform.localScale=Vector3.one*.1f;var resized=detail.bounds;Call(engine,"UpdateShadowBounds",i,resized,detail.localBounds,detail.isPartOfStaticBatch);
        Hidden(engine,i,true,"zero threshold resized owner");Counts(group,1,0,1,"zero threshold retains hidden link and preserved size");
        Check(((Bounds)Get(entry,"rawBounds")).Equals(resized)&&(int)Get(entry,"version")==version&&(bool)Get(entry,"admitted")&&(bool)Get(entry,"desired")&&(int)Get(entry,"occludedSamples")==3&&!((HashSet<int>)Get(packet,"invalidatedEntries")).Contains(i),"zero threshold bounds-only update keeps shadow admission and version");
        Check(Drawn(lod)&&!(bool)Get(source,"Suppressed")&&(int)Get(engine,"ShadowLodsSuppressed")==0&&(long)Get(engine,"ShadowLodWrites")==writes&&(long)Get(engine,"StateWrites")==allWrites&&(long)Get(engine,"RestoreTransitions")==restores&&(long)Get(engine,"CoverageInvalidations")==invalidations,"zero threshold bounds update performs no restore or native write");
        Call(engine,"UpdateShadowBounds",i,resized,detail.localBounds,detail.isPartOfStaticBatch);Repeat(engine,i,true,"zero threshold duplicate hide");Counts(group,1,0,1,"zero threshold duplicate bounds");
        Check((int)Get(entry,"version")==version&&(long)Get(engine,"RestoreTransitions")==restores&&(long)Get(engine,"ShadowLodWrites")==writes&&(long)Get(engine,"StateWrites")==allWrites,"zero threshold duplicate bounds remains owned without writes");
        Call(engine,"RestoreAll");Counts(group,1,1,1,"zero threshold explicit RestoreAll");Check(Drawn(detail)&&detail.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On&&Drawn(lod),"zero threshold explicit restore recovers native modes");
        Call(gate,"Restore");Check(Drawn(detail)&&!lod.enabled&&lod.forceRenderingOff&&lod.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"zero threshold gate exit restores exact saved flags");
    }
    // Suppression disables the LOD (leaving Unity's scene walk); draw re-enables, including an inherited disabled+forced LOD.
    {
        var gate=Gate();var a=Cube("disable detail");var lod=Cube("disable LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,a,true,false);Snapshot(gate,lod,false,true);
        var engine=Engine(gate,false,0);int ai=Register(engine,a);var source=Group(gate,new[]{a},lod);Call(engine,"InitializeShadowLods");var state=LodState(LinkedGroup(engine,a));
        Check(Drawn(lod)&&!OwnedBy(state)&&!(bool)Get(source,"Suppressed"),"disable: inherited disabled+forced LOD draws as enabled=true, force=false while a detail is visible");
        Call(engine,"Hide",ai);Check(Off(lod)&&OwnedBy(state)&&(bool)Get(source,"Suppressed")&&(int)Get(engine,"ShadowLodsSuppressed")==1,"disable: suppressed LOD ends enabled=false, forceRenderingOff=false and records disabledByUs");Repeat(engine,ai,true,"disable hide");
        Call(engine,"Restore",ai);Check(Drawn(lod)&&!OwnedBy(state)&&(int)Get(engine,"ShadowLodsSuppressed")==0,"disable: drawing again re-enables LOD and clears disabledByUs");Repeat(engine,ai,false,"disable restore");
        Call(engine,"Hide",ai);Check(Off(lod)&&OwnedBy(state),"disable: re-suppression disables again");
        Call(engine,"RestoreAll");Check(Drawn(lod)&&!OwnedBy(state)&&(int)Get(engine,"ShadowLodsSuppressed")==0,"disable: RestoreAll re-enables the LOD");
        Call(gate,"Restore");Check(!lod.enabled&&lod.forceRenderingOff,"disable: gate exit restores the exact inherited disabled+forced LOD flags");
    }
    // A LOD with a known external enabled writer keeps the forceRenderingOff path and never disables.
    {
        var gate=Gate();var a=Cube("external detail");var lod=Cube("external LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,a,true,false);Snapshot(gate,lod,true,false);
        ((HashSet<Renderer>)Get(gate,"_externalEnabledWriters")).Add(lod);
        var engine=Engine(gate,false,0);int ai=Register(engine,a);var source=Group(gate,new[]{a},lod);Call(engine,"InitializeShadowLods");var state=LodState(LinkedGroup(engine,a));
        Check((bool)Call(gate,"HasExternalEnabledWriter",lod)&&Drawn(lod),"external writer: gate reports the writer and LOD starts drawn");
        Call(engine,"Hide",ai);Check(Forced(lod)&&!OwnedBy(state)&&(bool)Get(source,"Suppressed"),"external writer: suppressed LOD keeps enabled=true with forceRenderingOff and no disabledByUs");Repeat(engine,ai,true,"external writer hide");
        Call(engine,"Restore",ai);Check(Drawn(lod)&&!OwnedBy(state),"external writer: draw clears forceRenderingOff");
        Call(engine,"Hide",ai);Call(engine,"RestoreAll");Check(Drawn(lod),"external writer: RestoreAll clears forceRenderingOff");Call(gate,"Restore");Check(Drawn(lod),"external writer: gate exit restores saved flags");
    }
    // An external re-enable while suppressed is relinquished: enabled=false is never rewritten over it.
    {
        var gate=Gate();var a=Cube("relinquish detail");var lod=Cube("relinquish LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,a,true,false);Snapshot(gate,lod,true,false);
        var engine=Engine(gate,false,0);int ai=Register(engine,a);var source=Group(gate,new[]{a},lod);Call(engine,"InitializeShadowLods");var state=LodState(LinkedGroup(engine,a));
        Call(engine,"Hide",ai);Check(Off(lod)&&OwnedBy(state),"relinquish: LOD disabled by us");
        lod.enabled=true;Call(engine,"WriteShadowLod",state);Check(lod.enabled&&!OwnedBy(state),"relinquish: external re-enable is not overwritten with enabled=false and the flag is cleared");
        Call(engine,"RestoreAll");Check(Drawn(lod)&&(int)Get(engine,"ShadowLodsSuppressed")==0,"relinquish: RestoreAll leaves the LOD drawn");
        Call(gate,"Restore");Check(Drawn(lod),"relinquish: gate snapshot owns the exact restore");
    }
    // Without a gate the engine falls back to forceRenderingOff and never disables.
    {
        var gate=Gate();var lod=Cube("no gate LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,true,false);
        var engine=Engine(gate,false,0);
        try
        {
            Set(engine,"_pc",null);
            var state=Activator.CreateInstance(et.GetNestedType("ShadowLodState",BindingFlags.NonPublic),true);Set(state,"renderer",lod);Set(state,"suppressed",true);
            Call(engine,"WriteShadowLod",state);Check(Forced(lod)&&!OwnedBy(state),"no gate: suppression keeps forceRenderingOff, enabled stays true and disabledByUs stays clear");
            Set(state,"suppressed",false);lod.enabled=false;Call(engine,"WriteShadowLod",state);Check(Drawn(lod)&&!OwnedBy(state),"no gate: draw clears forceRenderingOff and still enables an inherited-disabled LOD");
        }
        finally{Set(engine,"_pc",gate);}
    }
    Check(EditorApplication.isPaused,"Editor remains paused");
    return "SHADOW_POLICY_CPU_PASS checks="+checks+"; real MeshRenderer flags; raw diameter/zero/equality/padded-box contrast; startup and exact restore; default/all-linked/shared/unlinked/destroyed/size-group LODs suppressed via enabled=false with disabledByUs, drawn/RestoreAll re-enable, inherited disabled+forced LOD enabled on draw, external-enabled-writer and no-gate forceRenderingOff fallback, external re-enable relinquish; actual RetireEntry/AddCandidate replacement lifecycle and growing/shrinking/zero-threshold UpdateShadowBounds; exact linked/visible/preserved counts, revoked version/admission, duplicate transitions and ShadowLodWrites. Injected post-discovery ShadowGroups, matching proof state and post-drain gate snapshot; PC group discovery, worker draining, GPU rendering and live raid not exercised.";
}
finally
{
    try{foreach(var engine in engines)Call(engine,"RestoreAll");}
    finally
    {
        try{foreach(var gate in gates)Call(gate,"Restore");}
        finally{foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);EditorApplication.isPaused=true;}
    }
}
