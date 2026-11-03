// Paused, CPU-only checks of the built runtime with real MeshRenderer native flags.
// Injects the gate's post-discovery ShadowGroups/snapshot; does not exercise PC discovery or worker draining.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
var layout=Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcLayout",true),true);
var worker=((FieldInfo)KitGet(layout,"Threads")).DeclaringType;var switcher=((FieldInfo)KitGet(layout,"SwitcherRenderers")).DeclaringType;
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
    var snapshot=KitNew(gate,"Snapshot");
    KitSet(snapshot,"_workerDisabled",KitStatic(worker,"disableWorkThread"));KitSet(snapshot,"_switchersAllowed",KitStatic(switcher,"AllowRuntimeUpdate"));KitSet(gate,"_snapshot",snapshot);return gate;
}
void Snapshot(object gate,MeshRenderer r,bool enabled,bool forced,bool startup=false)
{
    r.enabled=enabled;r.forceRenderingOff=forced;
    var saved=KitNew(gate,"Flags");KitSet(saved,"Enabled",enabled);KitSet(saved,"Forced",forced);
    ((System.Collections.IDictionary)KitGet(KitGet(gate,"_snapshot"),"_renderers")).Add(r,saved);
    if(startup)((HashSet<Renderer>)KitGet(gate,"_startupHidden")).Add(r);
}
object Engine(object gate,bool preserve,float threshold)
{
    // The kit binds real settings; DisableHiddenLodGroups is pinned off because this fixture formerly left it unbound (engine fallback false).
    var settings=KitSettings(assembly,("KeepShadows",preserve),("PreservedShadowMinDiameter",threshold),("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("BoundsScale",1.05f),("BoundsPadding",.75f),("DisableHiddenLodGroups",false));
    var engine=KitEngine(assembly,32,settings,KitHost(assembly,null,"D"),gate);engines.Add(engine);
    Check((float)KitGet(KitShadows(engine),"_policy.PreservedMinDiameter")==threshold,"D captures configured diameter threshold");return engine;
}
int Entry(object engine,MeshRenderer r,bool startup=false)
{
    int index=KitInjectEntry(engine,r,0);var registry=KitRegistry(engine);KitCall(registry,"SetBounds",index,r.bounds,default(Bounds),false);KitCall(registry,"SetStartupCandidate",index,startup);
    KitCall(registry,"Index",index);
    var box=Activator.CreateInstance(KitBoxType(assembly));KitSet(box,"valid",1u);KitSet(box,"center",r.bounds.center);KitSet(box,"extent",r.bounds.extents+Vector3.one*100f);KitSetBox(engine,index,box);
    return index;
}
Bounds Raw(object engine,int index)=>(Bounds)KitCall(KitRegistry(engine),"RawBounds",index);
object Group(object gate,MeshRenderer[] details,params MeshRenderer[] shadows)
{
    var group=KitNew(gate,"ShadowLodGroup");
    foreach(var r in details)((HashSet<Renderer>)KitGet(group,"_details")).Add(r);
    foreach(var r in shadows){((HashSet<Renderer>)KitGet(group,"_shadows")).Add(r);((HashSet<Renderer>)KitGet(gate,"ShadowLods")).Add(r);}
    ((System.Collections.IList)KitGet(gate,"ShadowGroups")).Add(group);return group;
}
bool Drawn(MeshRenderer r)=>r.enabled&&!r.forceRenderingOff;
// PC shadow LODs are suppressed via enabled=false unless another writer owns enabled; forceRenderingOff is then the fallback.
bool Off(MeshRenderer r)=>!r.enabled&&!r.forceRenderingOff;
bool Forced(MeshRenderer r)=>r.enabled&&r.forceRenderingOff;
object LodState(object engineGroup)=>((Array)KitGet(engineGroup,"shadows")).GetValue(0);
bool OwnedBy(object state)=>(bool)KitGet(state,"disabledByUs");
void Hidden(object engine,int index,bool shadows,string label)
{
    var r=KitRenderer(engine,index);
    Check(KitOwned(engine,index),label+" owned");
    Check(r.enabled&&(shadows?!r.forceRenderingOff&&r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly:r.forceRenderingOff&&r.shadowCastingMode==(UnityEngine.Rendering.ShadowCastingMode)KitCall(KitLedger(engine),"OldShadow",index)),label+" native hide policy");
}
void Repeat(object engine,int index,bool hide,string label)
{
    long writes=KitStat(KitShadows(engine),"ShadowLodWrites"),all=KitStat(KitOwner(engine,"StateWrites"),"StateWrites");if(hide)KitHide(engine,index);else KitRestore(engine,index);
    Check(KitStat(KitShadows(engine),"ShadowLodWrites")==writes&&KitStat(KitOwner(engine,"StateWrites"),"StateWrites")==all,label+" repeated transition has no writes");
}
object LinkedGroup(object engine,MeshRenderer r)=>((System.Collections.IList)((System.Collections.IDictionary)KitGet(KitShadows(engine),"_rendererGroups"))[r])[0];
void Counts(object group,int linked,int visible,int preserved,string label)
{
    Check((int)KitGet(group,"linked")==linked&&(int)KitGet(group,"visible")==visible&&(int)KitGet(group,"preservedSizes")==preserved,label+" exact linked/visible/preservedSizes");
}
object Admit(object engine,int index)
{
    // Model a retained matching proof; registry invalidation must revoke both admission and its packet.
    var candidates=KitCandidates(engine);KitCall(candidates,"SetAdmitted",index,true);KitCall(candidates,"SetOccludedSamples",index,3);KitCall(candidates,"SetLastState",index,(byte)1);KitCall(KitConfirmation(engine),"AddDesired",index);
    var slot=KitNewQuerySlot(engine);KitSetPacketCoverageRecorded(engine,slot,true);
    var versions=new int[32];versions[index]=KitVersion(engine,index);KitSetPacketVersions(engine,slot,versions);((Array)KitGet(KitPipeline(engine),"_slots")).SetValue(slot,0);return slot;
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
        var padded=(Vector3)KitGet(KitBox(engine,i),"extent");
        Check(padded.magnitude*2f>threshold&&Raw(engine,i).extents.magnitude*2f==diameter,"unpadded raw diameter differs from oversized padded box");
        KitHide(engine,i);Hidden(engine,i,shadows,"ordinary policy "+policy);Repeat(engine,i,true,"ordinary hide");
        KitRestoreAll(engine);Check(Drawn(r)&&r.shadowCastingMode==original,"RestoreAll restores exact ordinary flags and shadow mode");Repeat(engine,i,false,"ordinary restore");
        KitCall(gate,"Restore");Check(Drawn(r)&&r.shadowCastingMode==original,"gate exit preserves exact ordinary flags");
    }
    foreach(int policy in new[]{0,1,2})foreach(int native in new[]{1,2,3})
    {
        var gate=Gate();var r=Cube("startup "+policy+"/"+native);r.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.TwoSided;
        bool enabled=(native&1)==0,forced=(native&2)!=0;Snapshot(gate,r,enabled,forced,true);
        float diameter=r.bounds.extents.magnitude*2f;var engine=Engine(gate,true,policy==0?0:policy==1?diameter+.5f:diameter);int i=Entry(engine,r,true);
        KitCall(KitSuppression(engine),"SeedStartupVisibility",i);bool preserve=policy!=1;
        if(preserve)Hidden(engine,i,true,"startup preserved policy "+policy);
        else Check(KitOwned(engine,i)&&r.forceRenderingOff&&r.enabled==enabled&&r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided,"startup small caster force-hidden without changing original mode");
        long writes=KitStat(KitOwner(engine,"StateWrites"),"StateWrites");KitCall(KitSuppression(engine),"SeedStartupVisibility",i);Check(KitStat(KitOwner(engine,"StateWrites"),"StateWrites")==writes,"startup duplicate is a no-op");
        KitRestoreAll(engine);Check(Drawn(r)&&r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided,"startup RestoreAll reveals baseline and restores shadow mode");
        KitCall(gate,"Restore");Check(r.enabled==enabled&&r.forceRenderingOff==forced&&r.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided,"startup gate exit restores exact inherited flags");
    }
    // Default preserves LODs even after all details hide, including every inherited native flag combination.
    foreach(int native in new[]{0,1,2,3})
    {
        var gate=Gate();var detail=Cube("default detail");var lod=Cube("default LOD "+native);lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
        bool enabled=(native&1)==0,forced=(native&2)!=0;Snapshot(gate,lod,enabled,forced);var engine=Engine(gate,true,0);int i=Entry(engine,detail);var group=Group(gate,new[]{detail},lod);
        KitCallAny(engine,"InitializeShadowLods");Check(Drawn(lod)&&!(bool)KitGet(group,"Suppressed"),"default initializes inherited disabled/forced LOD as drawn");
        KitHide(engine,i);Check(Drawn(lod)&&!(bool)KitGet(group,"Suppressed"),"default keeps LOD drawn with all details suppressed");Repeat(engine,i,true,"default LOD hide");
        KitRestoreAll(engine);Check(Drawn(lod)&&lod.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"default RestoreAll draws LOD without changing shadow mode");
        KitCall(gate,"Restore");Check(lod.enabled==enabled&&lod.forceRenderingOff==forced,"default gate restores exact LOD native flags");
    }
    {
        var gate=Gate();var a=Cube("all-linked A");var b=Cube("all-linked B");var lod=Cube("all-linked LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,false,true);
        var engine=Engine(gate,false,0);int ai=Entry(engine,a),bi=Entry(engine,b);var group=Group(gate,new[]{a,b},lod);KitCallAny(engine,"InitializeShadowLods");
        Check(Drawn(lod),"KeepShadows false starts drawn while details visible");long initial=KitStat(KitShadows(engine),"ShadowLodWrites");
        KitHide(engine,ai);Check(Drawn(lod)&&!(bool)KitGet(group,"Suppressed")&&KitStat(KitShadows(engine),"ShadowLodWrites")==initial,"one linked hide cannot suppress LOD");Repeat(engine,ai,true,"partial linked hide");
        KitHide(engine,bi);Check(Off(lod)&&(bool)KitGet(group,"Suppressed"),"all linked details suppress LOD via enabled=false without forceRenderingOff");Repeat(engine,bi,true,"all linked hide");
        KitRestore(engine,ai);Check(Drawn(lod)&&!(bool)KitGet(group,"Suppressed"),"any linked restore immediately reveals LOD");Repeat(engine,ai,false,"linked reveal");
        KitHide(engine,ai);Check(Off(lod),"re-suppress LOD before RestoreAll");KitRestoreAll(engine);Check(Drawn(lod)&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==0,"RestoreAll re-enables all linked LODs");
        KitCall(gate,"Restore");Check(!lod.enabled&&lod.forceRenderingOff,"gate exit restores disabled forced LOD exactly after RestoreAll");
    }
    {
        var gate=Gate();var a=Cube("shared A");var b=Cube("shared B");var lod=Cube("shared LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,true,false);
        var engine=Engine(gate,false,0);int ai=Entry(engine,a),bi=Entry(engine,b);var ga=Group(gate,new[]{a},lod);var gb=Group(gate,new[]{b},lod);KitCallAny(engine,"InitializeShadowLods");
        long initial=KitStat(KitShadows(engine),"ShadowLodWrites");KitHide(engine,ai);Check(Drawn(lod)&&(bool)KitGet(ga,"Suppressed")&&!(bool)KitGet(gb,"Suppressed")&&KitStat(KitShadows(engine),"ShadowLodWrites")==initial,"shared LOD draws for second group without transient writes");
        KitHide(engine,bi);Check(Off(lod)&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==1,"shared LOD suppresses only when both groups suppress");Repeat(engine,bi,true,"shared suppression");
        KitRestore(engine,ai);Check(Drawn(lod),"shared LOD reveals when first group wants it");KitHide(engine,ai);KitRestore(engine,bi);Check(Drawn(lod),"shared LOD reveals when second group wants it");
        KitRestoreAll(engine);KitCall(gate,"Restore");Check(Drawn(lod),"shared LOD exact original flags restored");
    }
    {
        var gate=Gate();var unregistered=Cube("unregistered detail");var lod=Cube("unlinked LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,false,true);
        var engine=Engine(gate,false,0);var group=Group(gate,new[]{unregistered},lod);KitCallAny(engine,"InitializeShadowLods");
        Check(Drawn(lod)&&!(bool)KitGet(group,"Suppressed"),"group with no D-registered linked entries stays drawn");KitRestoreAll(engine);KitCall(gate,"Restore");Check(!lod.enabled&&lod.forceRenderingOff,"unlinked LOD exact original flags restored");
    }
    // Largest linked unpadded diameter governs group preservation, with equality preserved.
    foreach(int policy in new[]{0,1,2})
    {
        var gate=Gate();var small=Cube("size small");small.transform.localScale=Vector3.one*.25f;var large=Cube("size large");var lod=Cube("size LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,true,false);
        float diameter=large.bounds.extents.magnitude*2f;float threshold=policy==0?diameter+.5f:policy==1?diameter:diameter-.5f;
        var engine=Engine(gate,true,threshold);int si=Entry(engine,small),li=Entry(engine,large);var group=Group(gate,new[]{small,large},lod);KitCallAny(engine,"InitializeShadowLods");
        KitHide(engine,si);Check(Drawn(lod),"small hidden detail alone keeps size-group LOD drawn");KitHide(engine,li);
        Check((policy==0?Off(lod):Drawn(lod))&&(bool)KitGet(group,"Suppressed")== (policy==0),"size-group uses largest raw diameter including exact threshold boundary");
        KitRestoreAll(engine);Check(Drawn(lod),"size group RestoreAll draws LOD");KitCall(gate,"Restore");
    }
    {
        var gate=Gate();var detail=Cube("destroy detail");var lod=Cube("destroy LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,false,false);
        var engine=Engine(gate,false,0);int i=Entry(engine,detail);Group(gate,new[]{detail},lod);KitCallAny(engine,"InitializeShadowLods");Object.DestroyImmediate(lod.gameObject);
        long writes=KitStat(KitShadows(engine),"ShadowLodWrites");KitHide(engine,i);KitRestoreAll(engine);KitCall(gate,"Restore");
        Check(KitStat(KitShadows(engine),"ShadowLodWrites")==writes,"destroyed LOD hide/reveal/gate restore does not throw or write");
    }
    // Retire a hidden real registry entry, then replace it with the same renderer.
    // Both policies must retain renderer-to-group membership without a phantom visible detail.
    foreach(bool preserve in new[]{false,true})
    {
        var gate=Gate();var a=Cube("retire/readd A "+preserve);var b=Cube("retire/readd B "+preserve);var lod=Cube("retire/readd LOD "+preserve);
        a.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.TwoSided;b.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
        Snapshot(gate,a,true,false);Snapshot(gate,b,true,false);Snapshot(gate,lod,false,true);
        float threshold=preserve?a.bounds.extents.magnitude*2f+.5f:0f;var engine=Engine(gate,preserve,threshold);
        int ai=KitRegister(engine,a),bi=KitRegister(engine,b);var source=Group(gate,new[]{a,b},lod);KitCallAny(engine,"InitializeShadowLods");var group=LinkedGroup(engine,a);
        var membership=((System.Collections.IDictionary)KitGet(KitShadows(engine),"_rendererGroups"))[a];int sizes=preserve?0:2;
        Counts(group,2,2,sizes,"retire/readd initial");Check(ReferenceEquals(group,LinkedGroup(engine,b))&&Drawn(lod),"both real candidates link to the same drawn group");
        KitHide(engine,ai);Hidden(engine,ai,false,"retire/readd first hidden");Counts(group,2,1,sizes,"retire/readd partial hide");
        KitHide(engine,bi);Hidden(engine,bi,false,"retire/readd second hidden");Counts(group,2,0,sizes,"retire/readd all hidden");
        Check(Off(lod)&&(bool)KitGet(source,"Suppressed")&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==1&&OwnedBy(LodState(group)),"retire/readd all-linked suppression before retirement disables LOD and records disabledByUs");
        var oldIncarnation=KitIncarnation(engine,ai);var oldView=KitCall(KitRegistry(engine),"At",ai);var packet=Admit(engine,ai);int version=KitVersion(engine,ai);long writes=KitStat(KitShadows(engine),"ShadowLodWrites"),restores=KitStat(KitOwner(engine,"RestoreTransitions"),"RestoreTransitions");
        KitRetire(engine,ai);
        Counts(group,1,0,preserve?0:1,"hidden retirement removes restored visibility and size");
        Check((bool)KitGet(oldView,"Retired")&&!KitOwned(engine,ai)&&(int)KitCall(KitShadows(engine),"GroupCount",ai)==0&&Drawn(a)&&a.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided,"retirement releases native flags and detaches old entry");
        Check(KitVersion(engine,ai)==version+1&&!KitAdmitted(engine,ai)&&!KitDesired(engine,ai)&&KitOccludedSamples(engine,ai)==0&&KitPacketInvalidated(engine,packet).Contains(ai),"retirement revokes old admission and retained packet");
        Check(KitSlotOf(engine,a)<0&&ReferenceEquals(membership,((System.Collections.IDictionary)KitGet(KitShadows(engine),"_rendererGroups"))[a]),"retirement removes registry index but retains renderer-group mapping");
        Check(Off(lod)&&(bool)KitGet(source,"Suppressed")&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==1&&KitStat(KitShadows(engine),"ShadowLodWrites")==writes+2&&KitStat(KitOwner(engine,"RestoreTransitions"),"RestoreTransitions")==restores+1,"retirement restores then detaches with no phantom visible detail");
        writes=KitStat(KitShadows(engine),"ShadowLodWrites");long allWrites=KitStat(KitOwner(engine,"StateWrites"),"StateWrites");KitRetire(engine,ai);
        Counts(group,1,0,preserve?0:1,"duplicate retirement");
        Check(KitVersion(engine,ai)==version+1&&KitStat(KitShadows(engine),"ShadowLodWrites")==writes&&KitStat(KitOwner(engine,"StateWrites"),"StateWrites")==allWrites&&KitStat(KitOwner(engine,"RestoreTransitions"),"RestoreTransitions")==restores+1,"duplicate retirement changes no version, flags or transitions");
        int oldVersion=KitVersion(engine,ai);int replacementIndex=KitRegister(engine,a);
        Check(replacementIndex==ai&&KitIncarnation(engine,replacementIndex)!=oldIncarnation&&KitVersion(engine,replacementIndex)>oldVersion&&(int)KitCall(KitRegistry(engine),"Incarnation",replacementIndex)>(int)KitGet(oldView,"Incarnation")&&!KitAdmitted(engine,replacementIndex),"AddCandidate reuses slot with a replacement incarnation and no admission");
        Check(ReferenceEquals(((Array)KitGet(KitShadows(engine),"_slotGroups")).GetValue(replacementIndex),membership)&&ReferenceEquals(group,LinkedGroup(engine,a)),"AddCandidate attaches replacement through persistent renderer mapping");
        Counts(group,2,1,sizes,"replacement is one visible link, not a phantom");
        Check(Drawn(lod)&&!(bool)KitGet(source,"Suppressed")&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==0&&!OwnedBy(LodState(group))&&KitStat(KitShadows(engine),"ShadowLodWrites")==writes+1,"visible replacement immediately reveals LOD once");
        writes=KitStat(KitShadows(engine),"ShadowLodWrites");KitAddCandidate(engine,a);Counts(group,2,1,sizes,"duplicate AddCandidate");
        Check(KitStat(KitShadows(engine),"ShadowLodWrites")==writes&&(int)KitGet(KitRegistry(engine),"Count")==2,"duplicate AddCandidate adds no link or LOD write");
        KitHide(engine,replacementIndex);Hidden(engine,replacementIndex,false,"replacement hidden");Counts(group,2,0,sizes,"replacement all-linked suppression");
        Check(Off(lod)&&(bool)KitGet(source,"Suppressed")&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==1&&KitStat(KitShadows(engine),"ShadowLodWrites")==writes+1,"replacement suppresses all-linked LOD under selected policy");Repeat(engine,replacementIndex,true,"replacement hide");
        KitRestore(engine,bi);Counts(group,2,1,sizes,"remaining detail restore");Check(Drawn(lod),"remaining detail restore reveals replacement group");Repeat(engine,bi,false,"remaining detail restore");
        KitRestoreAll(engine);Counts(group,2,2,sizes,"replacement RestoreAll has exactly two visible links");Check(Drawn(a)&&Drawn(b)&&Drawn(lod)&&a.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided&&b.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On,"replacement RestoreAll restores native detail modes");
        KitCall(gate,"Restore");Check(Drawn(a)&&Drawn(b)&&!lod.enabled&&lod.forceRenderingOff&&lod.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"replacement gate exit restores exact saved native flags");
    }
    // Cross the captured threshold in either direction while ownership is active.
    foreach(bool growing in new[]{true,false})
    {
        var gate=Gate();var detail=Cube("threshold crossing "+growing);detail.transform.localScale=Vector3.one*(growing ? .25f : 1f);detail.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.TwoSided;
        var lod=Cube("threshold crossing LOD "+growing);lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,detail,true,false);Snapshot(gate,lod,false,true);
        var engine=Engine(gate,true,1f);int i=KitRegister(engine,detail);var source=Group(gate,new[]{detail},lod);KitCallAny(engine,"InitializeShadowLods");var group=LinkedGroup(engine,detail);
        KitHide(engine,i);Hidden(engine,i,!growing,"crossing before resize");Counts(group,1,0,growing?0:1,"crossing before resize");
        Check((bool)KitGet(source,"Suppressed")==growing&&(growing?Off(lod):Drawn(lod)),"crossing starts in correct LOD policy");
        var packet=Admit(engine,i);int version=KitVersion(engine,i);long writes=KitStat(KitShadows(engine),"ShadowLodWrites"),restores=KitStat(KitOwner(engine,"RestoreTransitions"),"RestoreTransitions"),invalidations=KitStat(KitOwner(engine,"CoverageInvalidations"),"CoverageInvalidations"),coverageRestores=KitStat(KitOwner(engine,"CoverageRestorations"),"CoverageRestorations");
        detail.transform.localScale=Vector3.one*(growing?1f:.25f);var resized=detail.bounds;KitCall(KitLifecycle(engine),"UpdateShadowBounds",i,resized,detail.localBounds,detail.isPartOfStaticBatch);
        Check(!KitOwned(engine,i)&&Drawn(detail)&&detail.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided&&KitOwnedCount(engine)==0,"threshold crossing immediately releases native ownership");
        Check(KitVersion(engine,i)==version+1&&!KitAdmitted(engine,i)&&!KitDesired(engine,i)&&KitOccludedSamples(engine,i)==0&&(byte)KitCall(KitCandidates(engine),"LastState",i)==255&&KitPacketInvalidated(engine,packet).Contains(i),"threshold crossing revokes admission, confirmation and retained old-version proof");
        Check(Raw(engine,i).Equals(resized)&&((bool[])KitGet(KitShadows(engine),"_slotPreserved"))[i]==growing,"threshold crossing stores current raw bounds and size policy");
        Counts(group,1,1,growing?1:0,"threshold crossing restored visible count");
        Check(Drawn(lod)&&!(bool)KitGet(source,"Suppressed")&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==0&&KitStat(KitShadows(engine),"ShadowLodWrites")==writes+(growing?1:0),"threshold crossing reveals only when needed without transient LOD writes");
        Check(KitStat(KitOwner(engine,"RestoreTransitions"),"RestoreTransitions")==restores+1&&KitStat(KitOwner(engine,"CoverageInvalidations"),"CoverageInvalidations")==invalidations+1&&KitStat(KitOwner(engine,"CoverageRestorations"),"CoverageRestorations")==coverageRestores+1,"threshold crossing performs exactly one restore and proof invalidation");
        writes=KitStat(KitShadows(engine),"ShadowLodWrites");long allWrites=KitStat(KitOwner(engine,"StateWrites"),"StateWrites");KitCall(KitLifecycle(engine),"UpdateShadowBounds",i,resized,detail.localBounds,detail.isPartOfStaticBatch);
        Counts(group,1,1,growing?1:0,"duplicate threshold bounds");
        Check(KitVersion(engine,i)==version+1&&KitStat(KitOwner(engine,"StateWrites"),"StateWrites")==allWrites&&KitStat(KitShadows(engine),"ShadowLodWrites")==writes&&KitStat(KitOwner(engine,"RestoreTransitions"),"RestoreTransitions")==restores+1&&KitStat(KitOwner(engine,"CoverageInvalidations"),"CoverageInvalidations")==invalidations+1,"duplicate bounds update has no restore, version change or writes");
        // Direct Hide here models the later fresh-proof transition; old admission remains revoked.
        KitHide(engine,i);Hidden(engine,i,growing,"crossing subsequent hide");Counts(group,1,0,growing?1:0,"crossing subsequent hide");
        Check((growing?Drawn(lod):Off(lod))&&(bool)KitGet(source,"Suppressed")==!growing&&KitStat(KitShadows(engine),"ShadowLodWrites")==writes+(growing?0:1)&&!KitAdmitted(engine,i),"subsequent hide uses new size policy, not stale admission");Repeat(engine,i,true,"crossing subsequent hide");
        KitRestoreAll(engine);Counts(group,1,1,growing?1:0,"crossing RestoreAll");Check(Drawn(detail)&&detail.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.TwoSided&&Drawn(lod),"crossing RestoreAll restores native modes");Repeat(engine,i,false,"crossing restored");
        KitCall(gate,"Restore");Check(Drawn(detail)&&!lod.enabled&&lod.forceRenderingOff&&lod.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"crossing gate restores exact native flags");
    }
    {
        var gate=Gate();var detail=Cube("zero threshold resize");detail.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;var lod=Cube("zero threshold resize LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
        Snapshot(gate,detail,true,false);Snapshot(gate,lod,false,true);var engine=Engine(gate,true,0);int i=KitRegister(engine,detail);var source=Group(gate,new[]{detail},lod);KitCallAny(engine,"InitializeShadowLods");var group=LinkedGroup(engine,detail);
        KitHide(engine,i);var packet=Admit(engine,i);int version=KitVersion(engine,i);long writes=KitStat(KitShadows(engine),"ShadowLodWrites"),allWrites=KitStat(KitOwner(engine,"StateWrites"),"StateWrites"),restores=KitStat(KitOwner(engine,"RestoreTransitions"),"RestoreTransitions"),invalidations=KitStat(KitOwner(engine,"CoverageInvalidations"),"CoverageInvalidations");
        detail.transform.localScale=Vector3.one*.1f;var resized=detail.bounds;KitCall(KitLifecycle(engine),"UpdateShadowBounds",i,resized,detail.localBounds,detail.isPartOfStaticBatch);
        Hidden(engine,i,true,"zero threshold resized owner");Counts(group,1,0,1,"zero threshold retains hidden link and preserved size");
        Check(Raw(engine,i).Equals(resized)&&KitVersion(engine,i)==version&&KitAdmitted(engine,i)&&KitDesired(engine,i)&&KitOccludedSamples(engine,i)==3&&!KitPacketInvalidated(engine,packet).Contains(i),"zero threshold bounds-only update keeps shadow admission and version");
        Check(Drawn(lod)&&!(bool)KitGet(source,"Suppressed")&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==0&&KitStat(KitShadows(engine),"ShadowLodWrites")==writes&&KitStat(KitOwner(engine,"StateWrites"),"StateWrites")==allWrites&&KitStat(KitOwner(engine,"RestoreTransitions"),"RestoreTransitions")==restores&&KitStat(KitOwner(engine,"CoverageInvalidations"),"CoverageInvalidations")==invalidations,"zero threshold bounds update performs no restore or native write");
        KitCall(KitLifecycle(engine),"UpdateShadowBounds",i,resized,detail.localBounds,detail.isPartOfStaticBatch);Repeat(engine,i,true,"zero threshold duplicate hide");Counts(group,1,0,1,"zero threshold duplicate bounds");
        Check(KitVersion(engine,i)==version&&KitStat(KitOwner(engine,"RestoreTransitions"),"RestoreTransitions")==restores&&KitStat(KitShadows(engine),"ShadowLodWrites")==writes&&KitStat(KitOwner(engine,"StateWrites"),"StateWrites")==allWrites,"zero threshold duplicate bounds remains owned without writes");
        KitRestoreAll(engine);Counts(group,1,1,1,"zero threshold explicit RestoreAll");Check(Drawn(detail)&&detail.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On&&Drawn(lod),"zero threshold explicit restore recovers native modes");
        KitCall(gate,"Restore");Check(Drawn(detail)&&!lod.enabled&&lod.forceRenderingOff&&lod.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"zero threshold gate exit restores exact saved flags");
    }
    // Suppression disables the LOD (leaving Unity's scene walk); draw re-enables, including an inherited disabled+forced LOD.
    {
        var gate=Gate();var a=Cube("disable detail");var lod=Cube("disable LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,a,true,false);Snapshot(gate,lod,false,true);
        var engine=Engine(gate,false,0);int ai=KitRegister(engine,a);var source=Group(gate,new[]{a},lod);KitCallAny(engine,"InitializeShadowLods");var state=LodState(LinkedGroup(engine,a));
        Check(Drawn(lod)&&!OwnedBy(state)&&!(bool)KitGet(source,"Suppressed"),"disable: inherited disabled+forced LOD draws as enabled=true, force=false while a detail is visible");
        KitHide(engine,ai);Check(Off(lod)&&OwnedBy(state)&&(bool)KitGet(source,"Suppressed")&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==1,"disable: suppressed LOD ends enabled=false, forceRenderingOff=false and records disabledByUs");Repeat(engine,ai,true,"disable hide");
        KitRestore(engine,ai);Check(Drawn(lod)&&!OwnedBy(state)&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==0,"disable: drawing again re-enables LOD and clears disabledByUs");Repeat(engine,ai,false,"disable restore");
        KitHide(engine,ai);Check(Off(lod)&&OwnedBy(state),"disable: re-suppression disables again");
        KitRestoreAll(engine);Check(Drawn(lod)&&!OwnedBy(state)&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==0,"disable: RestoreAll re-enables the LOD");
        KitCall(gate,"Restore");Check(!lod.enabled&&lod.forceRenderingOff,"disable: gate exit restores the exact inherited disabled+forced LOD flags");
    }
    // A LOD with a known external enabled writer keeps the forceRenderingOff path and never disables.
    {
        var gate=Gate();var a=Cube("external detail");var lod=Cube("external LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,a,true,false);Snapshot(gate,lod,true,false);
        ((HashSet<Renderer>)KitGet(gate,"_externalEnabledWriters")).Add(lod);
        var engine=Engine(gate,false,0);int ai=KitRegister(engine,a);var source=Group(gate,new[]{a},lod);KitCallAny(engine,"InitializeShadowLods");var state=LodState(LinkedGroup(engine,a));
        Check((bool)KitCall(gate,"HasExternalEnabledWriter",lod)&&Drawn(lod),"external writer: gate reports the writer and LOD starts drawn");
        KitHide(engine,ai);Check(Forced(lod)&&!OwnedBy(state)&&(bool)KitGet(source,"Suppressed"),"external writer: suppressed LOD keeps enabled=true with forceRenderingOff and no disabledByUs");Repeat(engine,ai,true,"external writer hide");
        KitRestore(engine,ai);Check(Drawn(lod)&&!OwnedBy(state),"external writer: draw clears forceRenderingOff");
        KitHide(engine,ai);KitRestoreAll(engine);Check(Drawn(lod),"external writer: RestoreAll clears forceRenderingOff");KitCall(gate,"Restore");Check(Drawn(lod),"external writer: gate exit restores saved flags");
    }
    // An external re-enable while suppressed is relinquished: enabled=false is never rewritten over it.
    {
        var gate=Gate();var a=Cube("relinquish detail");var lod=Cube("relinquish LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,a,true,false);Snapshot(gate,lod,true,false);
        var engine=Engine(gate,false,0);int ai=KitRegister(engine,a);var source=Group(gate,new[]{a},lod);KitCallAny(engine,"InitializeShadowLods");var state=LodState(LinkedGroup(engine,a));
        KitHide(engine,ai);Check(Off(lod)&&OwnedBy(state),"relinquish: LOD disabled by us");
        lod.enabled=true;KitCall(KitShadows(engine),"WriteShadowLod",state);Check(lod.enabled&&!OwnedBy(state),"relinquish: external re-enable is not overwritten with enabled=false and the flag is cleared");
        KitRestoreAll(engine);Check(Drawn(lod)&&KitStat(KitShadows(engine),"ShadowLodsSuppressed")==0,"relinquish: RestoreAll leaves the LOD drawn");
        KitCall(gate,"Restore");Check(Drawn(lod),"relinquish: gate snapshot owns the exact restore");
    }
    // Without a gate the engine falls back to forceRenderingOff and never disables.
    {
        var gate=Gate();var lod=Cube("no gate LOD");lod.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;Snapshot(gate,lod,true,false);
        var engine=Engine(gate,false,0);
        // The gate lives in three owners now (engine, shadow policy, disabled-LOD membership); "no gate" clears all of them.
        var shadows=KitShadows(engine);var lods=KitLodMembership(engine);
        try
        {
            KitSet(engine,"_pc",null);KitSet(shadows,"_gate",null);KitSet(lods,"_pc",null);
            var state=Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.ShadowLodState",true),true);KitSet(state,"renderer",lod);KitSet(state,"suppressed",true);
            KitCall(shadows,"WriteShadowLod",state);Check(Forced(lod)&&!OwnedBy(state),"no gate: suppression keeps forceRenderingOff, enabled stays true and disabledByUs stays clear");
            KitSet(state,"suppressed",false);lod.enabled=false;KitCall(shadows,"WriteShadowLod",state);Check(Drawn(lod)&&!OwnedBy(state),"no gate: draw clears forceRenderingOff and still enables an inherited-disabled LOD");
        }
        finally{KitSet(engine,"_pc",gate);KitSet(shadows,"_gate",gate);KitSet(lods,"_pc",gate);}
    }
    Check(EditorApplication.isPaused,"Editor remains paused");
    return "SHADOW_POLICY_CPU_PASS checks="+checks+"; real MeshRenderer flags; raw diameter/zero/equality/padded-box contrast; startup and exact restore; default/all-linked/shared/unlinked/destroyed/size-group LODs suppressed via enabled=false with disabledByUs, drawn/RestoreAll re-enable, inherited disabled+forced LOD enabled on draw, external-enabled-writer and no-gate forceRenderingOff fallback, external re-enable relinquish; actual RetireEntry/AddCandidate replacement lifecycle and growing/shrinking/zero-threshold UpdateShadowBounds; exact linked/visible/preserved counts, revoked version/admission, duplicate transitions and ShadowLodWrites. Injected post-discovery ShadowGroups, matching proof state and post-drain gate snapshot; PC group discovery, worker draining, GPU rendering and live raid not exercised.";
}
finally
{
    try{foreach(var engine in engines)KitRestoreAll(engine);}
    finally
    {
        try{foreach(var gate in gates)KitCall(gate,"Restore");}
        finally{foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);EditorApplication.isPaused=true;}
    }
}
