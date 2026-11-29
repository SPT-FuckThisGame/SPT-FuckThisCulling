// CPU-only: invokes built runtime consumer methods with isolated renderer flags.
// No rendering, graphics commands, shader queries or gameplay hooks.
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
int checks=0;void Check(bool okay,string message){checks++;if(!okay)throw new Exception("Consumer fixture: "+message);}
// Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones ConsumeData/PreCull read.
var settings=KitSettings(assembly,("PreservedShadowRadius",1e9f),("StableQueries",1),("CoverJitterCycle",false),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f));
var host=KitHost(assembly,null,0);var engine=KitEngine(assembly,3,settings,host,null);
var stable=KitGet(settings,"StableQueries");var cover=KitGet(settings,"CoverJitterCycle");
// The kit initializes the full registry; restore the minimal state this fixture always ran with. The consumer and the slot lifecycle hold the gate the engine's _pc used to be, so they go null too (no uncertain follower).
KitSet(engine,"_pc",null);KitSet(KitFollowLanes(engine),"_gate",null);KitSet(KitLifecycle(engine),"_gate",null);KitSet(KitPipeline(engine),"_slots",null);KitSet(KitPipeline(engine),"_mask",0);KitSetGeneration(engine,0);KitSet(KitRegistry(engine),"_open",false);KitSet(KitRegistry(engine),"_eligibleLayerMask",-1);
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();
var cameraObject=new GameObject("FuckThisCulling CPU callback fixture");var other=cameraObject.AddComponent<Camera>();other.enabled=false;
var data=new uint[5];
void Consume(uint packed,bool debug=false){data[4]=packed;KitConsume(engine,data,debug);}
long Stat(string name)=>KitStat(KitOwner(engine,name),name);double TimingMs(string name)=>KitTimingMs(KitOwner(engine,name),name);
try
{
    for(int i=0;i<3;i++)
    {
        var go=new GameObject("FuckThisCulling CPU renderer "+i);objects.Add(go);var renderer=go.AddComponent<MeshRenderer>();renderers.Add(renderer);renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
        KitInjectEntry(engine,renderer,i);
    }
    Consume(1u|1u<<8);
    Check(KitOwnedCount(engine)==2,"two occluded acquired");Check(Stat("ApplyOperations")==2,"two queued operations");
    long writes=Stat("StateWrites");Consume(1u|1u<<8);Check(Stat("StateWrites")==writes,"unchanged hidden entries do not write");Check(Stat("ApplyOperations")==0,"unchanged hidden entries do not queue");
    Check(Stat("LastNewHides")==0&&Stat("LastNewRestores")==0,"held suppression is not reported as new transitions");
    Consume(2u<<8|1u<<16);Check(KitOwnedCount(engine)==1,"two swap-removals and one acquisition");
    Check(!(KitOwned(engine,0))&&!(KitOwned(engine,1))&&KitOwned(engine,2),"signed queue preserves correct renderer indices");
    Check(KitSuppressed(engine).SequenceEqual(new[]{0,0,1}),"category suppression counts");
    Consume(3u|3u<<8|2u<<16);Check(KitOwnedCount(engine)==0,"uncertain restores owned pane");Check(KitInFrustum(engine).SequenceEqual(new[]{0,0,1}),"outside excluded and uncertainty included in frustum count");
    writes=Stat("StateWrites");Consume(1u|1u<<8|1u<<16,true);Check(Stat("StateWrites")==writes,"debug with no ownership has no writes");Check(Stat("ApplyOperations")==0,"debug avoids per-entry restore queue");
    renderers[0].enabled=false;Consume(1);Check(KitAlreadyDisabled(engine)[0]==1,"external disabled counted");Check(!KitOwned(engine,0),"external disabled not acquired");
    renderers[0].enabled=true;Consume(1);Check(!KitOwned(engine,0),"external observation is throttled");KitCall(KitHideQueue(engine),"SetNextStatusCheck",0,0f);Consume(1);Check(KitOwned(engine,0),"bounded observation notices externally re-enabled renderer");
    Consume(1,true);Check(KitOwnedCount(engine)==0&&renderers[0].shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On,"debug transition restores owned set");Check(Stat("ApplyOperations")==1,"debug restoration counted once");
    var watch=System.Diagnostics.Stopwatch.StartNew();KitSetAny(engine,"_watch",watch);KitSetAny(engine,"ConsumeMs",.125);System.Threading.Thread.Sleep(25);
    KitCall(engine,"PreCull",other);Check(TimingMs("ConsumeMs")==.125,"unrelated callback cannot contaminate gameplay consume timer");Check(Stat("OtherCallbacks")==1&&Stat("OtherRestorations")==0,"callback observed without inventing restoration");
    Consume(1);KitCall(engine,"PreCull",other);Check(KitOwnedCount(engine)==0,"other-camera fail-open preserved");Check(Stat("OtherRestorations")==1&&Stat("OtherRestoredRenderers")==1,"actual other-camera restoration counted");Check(TimingMs("ConsumeMs")==.125,"real other-camera restoration also separately timed");
    Check(Stat("HideTransitions")==5&&Stat("RestoreTransitions")==5,"lifetime counts track ownership transitions exactly");
    KitSet(stable,"_typedValue",8);KitCall(KitConfirmation(engine),"ResetClassification");
    for(int i=0;i<7;i++){Consume(1);Check(!KitOwned(engine,0),"confirmation remains visible before eighth sample");}
    Consume(1);Check(KitOwned(engine,0),"eighth successive occluded sample admits");Consume(2);Check(!KitOwned(engine,0),"uncertainty restores immediately after admission");
    for(int cycle=0;cycle<8;cycle++){for(int i=0;i<7;i++)Consume(1);Check(!KitOwned(engine,0),"jitter-sensitive candidate never reaches confirmation");Consume(0);}
    KitCall(KitConfirmation(engine),"ResetClassification");var fake=KitNewQuerySlot(engine);KitSet(fake,"token",400);KitSet(engine,"_retained",fake);
    for(int i=0;i<16;i++)Consume(1);Check(KitOccludedSamples(engine,0)==1&&!KitOwned(engine,0),"same retained token cannot advance confirmation");
    for(int token=401;token<=407;token++){KitSet(fake,"token",token);Consume(1);}Check(KitOwned(engine,0),"eight distinct accepted tokens admit");
    KitRestoreAll(engine);KitSet(KitConfirmation(engine),"_classificationInvalid",true);KitSet(fake,"token",408);Consume(1);Check(!KitOwned(engine,0)&&KitOccludedSamples(engine,0)==1,"invalidated view restarts proof");
    KitSet(engine,"_retained",null);KitSet(stable,"_typedValue",1);KitCall(KitConfirmation(engine),"ResetClassification");Consume(1);KitSet(KitRegistry(engine),"_eligibleLayerMask",1);other.cullingMask=1<<28;
    KitCall(engine,"PreCull",other);Check(KitOwned(engine,0),"disjoint ambient layer cannot trigger world restoration");other.cullingMask=1;
    var captureTarget=new RenderTexture(16,16,0);other.targetTexture=captureTarget;other.orthographic=true;KitCall(engine,"PreCull",other);Check(KitOwned(engine,0),"orthographic render-texture capture camera cannot trigger world restoration");
    other.orthographic=false;KitCall(engine,"PreCull",other);Check(!KitOwned(engine,0),"overlapping perspective render-texture camera retains fail-open restoration");
    other.targetTexture=null;UnityEngine.Object.DestroyImmediate(captureTarget);
    var matrix=Matrix4x4.Perspective(60,1.8f,.03f,10000);var render=matrix;render.m02=1.8f/2340;render.m12=-1.8f/1264;
    var helper=KitPartType(assembly,"StableProjection").GetMethod("StableQueryProjection",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
    Matrix4x4 Stable(Matrix4x4 actual,Matrix4x4 original)=>(Matrix4x4)helper.Invoke(null,new object[]{actual,original,2340,1264});
    var fixedMatrix=Stable(render,matrix);Check(fixedMatrix.m02==matrix.m02&&fixedMatrix.m12==matrix.m12,"subpixel jitter removed");
    render.m22+=.000005f;fixedMatrix=Stable(render,matrix);Check(fixedMatrix.m22==render.m22,"rendered depth terms preserved exactly");
    render.m02=.01f;fixedMatrix=Stable(render,matrix);Check(fixedMatrix.m02==render.m02,"large jitter falls back");render=matrix;render.m00+=.01f;Check(Stable(render,matrix).m00==render.m00,"FOV changes fall back");
    render=matrix;render.m02=float.NaN;Check(float.IsNaN(Stable(render,matrix).m02),"invalid render projection remains fail-open input");
    var taa=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("UnityEngine.Rendering.PostProcessing.TemporalAntialiasing")).First(t=>t!=null);
    var phaseField=taa.GetField("k_SampleCount",BindingFlags.Static|BindingFlags.Public);var repeatProperty=taa.GetProperty("JitterSamplesGeneratorRepeatCount",BindingFlags.Static|BindingFlags.Public);
    int originalPhases=(int)phaseField.GetValue(null),originalRepeat=(int)repeatProperty.GetValue(null);
    try
    {
        KitSet(cover,"_typedValue",true);KitSet(stable,"_typedValue",8);repeatProperty.SetValue(null,1);
        var slotArray=Array.CreateInstance(KitQuerySlotType(assembly),3);KitSet(KitPipeline(engine),"_slots",slotArray);
        foreach(int phases in new[]{8,18,32})
        {
            phaseField.SetValue(null,phases);KitRestoreAll(engine);KitCall(KitConfirmation(engine),"ResetClassification");
            for(int i=1;i<phases;i++){Consume(1);Check(!KitOwned(engine,0),"native jitter cycle held visible before full coverage "+phases);}
            Consume(1);Check(KitOwned(engine,0),"native TAA/DLSS/FSR cycle admitted "+phases);Consume(0);Check(!KitOwned(engine,0),"native cycle still restores immediately");
        }
        phaseField.SetValue(null,18);KitCall(KitConfirmation(engine),"ResetClassification");for(int i=0;i<18;i++)Consume(1);
        Check((bool)KitCallAny(engine,"RefreshConfirmationPolicy",18,18,18),"first observed native policy initializes");
        Check((bool)KitCallAny(engine,"RefreshConfirmationPolicy",18,36,36)&&KitOwned(engine,0)&&Stat("EffectiveConfirmationQueries")==36,"repeat-only cycle change keeps ownership and raises the requirement");
        Check((bool)KitCallAny(engine,"RefreshConfirmationPolicy",18,18,18)&&KitOwned(engine,0),"repeat-only cycle revert keeps ownership");
        Check(!(bool)KitCallAny(engine,"RefreshConfirmationPolicy",8,8,8)&&!KitOwned(engine,0)&&(bool)KitGet(KitConfirmation(engine),"_classificationInvalid"),"jitter position change restores and invalidates old proof");
        phaseField.SetValue(null,8);Consume(1);Check(!KitOwned(engine,0)&&KitOccludedSamples(engine,0)==1,"new cycle begins fresh proof");
        var policy=assembly.GetType("FuckThisCulling.Engine.JitterConfirmation");var required=policy.GetMethod("Required",BindingFlags.Static|BindingFlags.NonPublic);
        int Required(int minimum,bool automatic,int phases,int repeats)=>(int)required.Invoke(null,new object[]{minimum,automatic,phases,repeats});
        Check(Required(8,true,18,1)==18&&Required(8,true,8,1)==8,"DLSS and native TAA differ without mode-name hardcoding");
        Check(Required(32,true,18,1)==32,"user minimum preserved");Check(Required(8,true,18,2)==36,"repeated samples covered");
        Check(Required(8,false,18,1)==8,"aggressive optout available");Check(Required(1,true,0,-1)==1,"invalid native counts fail conservatively");Check(Required(1,true,int.MaxValue,int.MaxValue)==int.MaxValue,"cycle multiplication cannot overflow");
    }
    finally{phaseField.SetValue(null,originalPhases);repeatProperty.SetValue(null,originalRepeat);KitSet(cover,"_typedValue",false);}
    var result="CONSUMER_FIXTURE_PASS checks="+checks+"; signed queue, debug/no-op paths, external disable/re-enable, uncertainty/outside, transition counts, camera callback attribution and timer regression. CPU-only; no client-performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/consumer-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{KitRestoreAll(engine);foreach(var go in objects)Object.DestroyImmediate(go);Object.DestroyImmediate(cameraObject);}
