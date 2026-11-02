// CPU-only: invokes built runtime consumer methods with isolated renderer flags.
// No rendering, graphics commands, shader queries or gameplay hooks.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var engineType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var pluginType=assembly.GetType("FuckThisCulling.Plugin",true);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object obj,string name,object value)=>obj.GetType().GetField(name,flags).SetValue(obj,value);
object Get(object obj,string name)=>obj.GetType().GetField(name,flags).GetValue(obj);
object Call(object obj,string name,params object[] args)=>obj.GetType().GetMethod(name,flags).Invoke(obj,args);
int checks=0;void Check(bool okay,string message){checks++;if(!okay)throw new Exception("Consumer fixture: "+message);}
var host=Empty(pluginType);var engine=Empty(engineType);
Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);Set(engine,"_budgetFrame",-1);
var genericEntry=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
var keep=Empty(genericEntry.MakeGenericType(typeof(bool)));Set(keep,"_typedValue",true);Set(host,"KeepShadows",keep);Set(engine,"_host",host);var stable=Empty(genericEntry.MakeGenericType(typeof(int)));Set(stable,"_typedValue",1);Set(host,"StableQueries",stable);var cover=Empty(genericEntry.MakeGenericType(typeof(bool)));Set(cover,"_typedValue",false);Set(host,"CoverJitterCycle",cover);
Set(engine,"_owned",new List<int>());Set(engine,"_desired",new List<int>());Set(engine,"_retry",new List<int>());Set(engine,"_waiting",new List<int>());Set(engine,"_eligibleLayerMask",-1);Set(engine,"_deltaCache",Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{3},null));Set(engine,"Suppressed",new int[3]);Set(engine,"InFrustum",new int[3]);Set(engine,"AlreadyDisabled",new int[3]);Set(engine,"_applyQueue",new int[3]);
var entryType=engineType.GetNestedType("Entry",BindingFlags.NonPublic);var boxType=engineType.GetNestedType("Box",BindingFlags.NonPublic);
var entries=(System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType));Set(engine,"_entries",entries);
var boxes=Array.CreateInstance(boxType,3);Set(engine,"_boxes",boxes);
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();
var cameraObject=new GameObject("FuckThisCulling CPU callback fixture");var other=cameraObject.AddComponent<Camera>();other.enabled=false;
var data=new uint[5];
void Consume(uint packed,bool debug=false){data[4]=packed;Call(engine,"ConsumeData",data,debug);}
try
{
    for(int i=0;i<3;i++)
    {
        var go=new GameObject("FuckThisCulling CPU renderer "+i);objects.Add(go);var renderer=go.AddComponent<MeshRenderer>();renderers.Add(renderer);renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
        var entry=Activator.CreateInstance(entryType,true);Set(entry,"renderer",renderer);Set(entry,"kind",(byte)i);entries.Add(entry);
        var box=Activator.CreateInstance(boxType);Set(box,"valid",1u);boxes.SetValue(box,i);
    }
    Consume(1u|1u<<8);
    Check(((List<int>)Get(engine,"_owned")).Count==2,"two occluded acquired");Check((int)Get(engine,"ApplyOperations")==2,"two queued operations");
    long writes=(long)Get(engine,"StateWrites");Consume(1u|1u<<8);Check((long)Get(engine,"StateWrites")==writes,"unchanged hidden entries do not write");Check((int)Get(engine,"ApplyOperations")==0,"unchanged hidden entries do not queue");
    Check((int)Get(engine,"LastNewHides")==0&&(int)Get(engine,"LastNewRestores")==0,"held suppression is not reported as new transitions");
    Consume(2u<<8|1u<<16);Check(((List<int>)Get(engine,"_owned")).Count==1,"two swap-removals and one acquisition");
    Check(!((bool)Get(entries[0],"owned"))&&!((bool)Get(entries[1],"owned"))&&(bool)Get(entries[2],"owned"),"signed queue preserves correct renderer indices");
    Check(((int[])Get(engine,"Suppressed")).SequenceEqual(new[]{0,0,1}),"category suppression counts");
    Consume(3u|3u<<8|2u<<16);Check(((List<int>)Get(engine,"_owned")).Count==0,"uncertain restores owned pane");Check(((int[])Get(engine,"InFrustum")).SequenceEqual(new[]{0,0,1}),"outside excluded and uncertainty included in frustum count");
    writes=(long)Get(engine,"StateWrites");Consume(1u|1u<<8|1u<<16,true);Check((long)Get(engine,"StateWrites")==writes,"debug with no ownership has no writes");Check((int)Get(engine,"ApplyOperations")==0,"debug avoids per-entry restore queue");
    renderers[0].enabled=false;Consume(1);Check(((int[])Get(engine,"AlreadyDisabled"))[0]==1,"external disabled counted");Check(!(bool)Get(entries[0],"owned"),"external disabled not acquired");
    renderers[0].enabled=true;Consume(1);Check(!(bool)Get(entries[0],"owned"),"external observation is throttled");Set(entries[0],"nextStatusCheck",0f);Consume(1);Check((bool)Get(entries[0],"owned"),"bounded observation notices externally re-enabled renderer");
    Consume(1,true);Check(((List<int>)Get(engine,"_owned")).Count==0&&renderers[0].shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On,"debug transition restores owned set");Check((int)Get(engine,"ApplyOperations")==1,"debug restoration counted once");
    var watch=System.Diagnostics.Stopwatch.StartNew();Set(engine,"_watch",watch);Set(engine,"ConsumeMs",.125);System.Threading.Thread.Sleep(25);
    Call(engine,"PreCull",other);Check((double)Get(engine,"ConsumeMs")==.125,"unrelated callback cannot contaminate gameplay consume timer");Check((long)Get(engine,"OtherCallbacks")==1&&(long)Get(engine,"OtherRestorations")==0,"callback observed without inventing restoration");
    Consume(1);Call(engine,"PreCull",other);Check(((List<int>)Get(engine,"_owned")).Count==0,"other-camera fail-open preserved");Check((long)Get(engine,"OtherRestorations")==1&&(long)Get(engine,"OtherRestoredRenderers")==1,"actual other-camera restoration counted");Check((double)Get(engine,"ConsumeMs")==.125,"real other-camera restoration also separately timed");
    Check((long)Get(engine,"HideTransitions")==5&&(long)Get(engine,"RestoreTransitions")==5,"lifetime counts track ownership transitions exactly");
    Set(stable,"_typedValue",8);Call(engine,"ResetClassification");
    for(int i=0;i<7;i++){Consume(1);Check(!(bool)Get(entries[0],"owned"),"confirmation remains visible before eighth sample");}
    Consume(1);Check((bool)Get(entries[0],"owned"),"eighth successive occluded sample admits");Consume(2);Check(!(bool)Get(entries[0],"owned"),"uncertainty restores immediately after admission");
    for(int cycle=0;cycle<8;cycle++){for(int i=0;i<7;i++)Consume(1);Check(!(bool)Get(entries[0],"owned"),"jitter-sensitive candidate never reaches confirmation");Consume(0);}
    Call(engine,"ResetClassification");var fake=Activator.CreateInstance(engineType.GetNestedType("Slot",BindingFlags.NonPublic),true);Set(fake,"token",400);Set(engine,"_retained",fake);
    for(int i=0;i<16;i++)Consume(1);Check((int)Get(entries[0],"occludedSamples")==1&&!(bool)Get(entries[0],"owned"),"same retained token cannot advance confirmation");
    for(int token=401;token<=407;token++){Set(fake,"token",token);Consume(1);}Check((bool)Get(entries[0],"owned"),"eight distinct accepted tokens admit");
    Call(engine,"RestoreAll");Set(engine,"_classificationInvalid",true);Set(fake,"token",408);Consume(1);Check(!(bool)Get(entries[0],"owned")&&(int)Get(entries[0],"occludedSamples")==1,"invalidated view restarts proof");
    Set(engine,"_retained",null);Set(stable,"_typedValue",1);Call(engine,"ResetClassification");Consume(1);Set(engine,"_eligibleLayerMask",1);other.cullingMask=1<<28;
    Call(engine,"PreCull",other);Check((bool)Get(entries[0],"owned"),"disjoint ambient layer cannot trigger world restoration");other.cullingMask=1;Call(engine,"PreCull",other);Check(!(bool)Get(entries[0],"owned"),"overlapping camera retains fail-open restoration");
    var matrix=Matrix4x4.Perspective(60,1.8f,.03f,10000);var render=matrix;render.m02=1.8f/2340;render.m12=-1.8f/1264;
    var helper=engineType.GetMethod("StableQueryProjection",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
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
        Set(cover,"_typedValue",true);Set(stable,"_typedValue",8);repeatProperty.SetValue(null,1);
        var slotArray=Array.CreateInstance(engineType.GetNestedType("Slot",BindingFlags.NonPublic),3);Set(engine,"_slots",slotArray);
        foreach(int phases in new[]{8,18,32})
        {
            phaseField.SetValue(null,phases);Call(engine,"RestoreAll");Call(engine,"ResetClassification");
            for(int i=1;i<phases;i++){Consume(1);Check(!(bool)Get(entries[0],"owned"),"native jitter cycle held visible before full coverage "+phases);}
            Consume(1);Check((bool)Get(entries[0],"owned"),"native TAA/DLSS/FSR cycle admitted "+phases);Consume(0);Check(!(bool)Get(entries[0],"owned"),"native cycle still restores immediately");
        }
        phaseField.SetValue(null,18);Call(engine,"ResetClassification");for(int i=0;i<18;i++)Consume(1);
        Check((bool)Call(engine,"RefreshConfirmationPolicy",18,18,18),"first observed native policy initializes");
        Check((bool)Call(engine,"RefreshConfirmationPolicy",18,36,36)&&(bool)Get(entries[0],"owned")&&(int)Get(engine,"EffectiveConfirmationQueries")==36,"repeat-only cycle change keeps ownership and raises the requirement");
        Check((bool)Call(engine,"RefreshConfirmationPolicy",18,18,18)&&(bool)Get(entries[0],"owned"),"repeat-only cycle revert keeps ownership");
        Check(!(bool)Call(engine,"RefreshConfirmationPolicy",8,8,8)&&!(bool)Get(entries[0],"owned")&&(bool)Get(engine,"_classificationInvalid"),"jitter position change restores and invalidates old proof");
        phaseField.SetValue(null,8);Consume(1);Check(!(bool)Get(entries[0],"owned")&&(int)Get(entries[0],"occludedSamples")==1,"new cycle begins fresh proof");
        var policy=assembly.GetType("FuckThisCulling.Engine.JitterConfirmation");var required=policy.GetMethod("Required",BindingFlags.Static|BindingFlags.NonPublic);
        int Required(int minimum,bool automatic,int phases,int repeats)=>(int)required.Invoke(null,new object[]{minimum,automatic,phases,repeats});
        Check(Required(8,true,18,1)==18&&Required(8,true,8,1)==8,"DLSS and native TAA differ without mode-name hardcoding");
        Check(Required(32,true,18,1)==32,"user minimum preserved");Check(Required(8,true,18,2)==36,"repeated samples covered");
        Check(Required(8,false,18,1)==8,"aggressive optout available");Check(Required(1,true,0,-1)==1,"invalid native counts fail conservatively");Check(Required(1,true,int.MaxValue,int.MaxValue)==int.MaxValue,"cycle multiplication cannot overflow");
    }
    finally{phaseField.SetValue(null,originalPhases);repeatProperty.SetValue(null,originalRepeat);Set(cover,"_typedValue",false);}
    var result="CONSUMER_FIXTURE_PASS checks="+checks+"; signed queue, debug/no-op paths, external disable/re-enable, uncertainty/outside, transition counts, camera callback attribution and timer regression. CPU-only; no client-performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/consumer-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{Call(engine,"RestoreAll");foreach(var go in objects)Object.DestroyImmediate(go);Object.DestroyImmediate(cameraObject);}
