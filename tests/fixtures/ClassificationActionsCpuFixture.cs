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
    Set(engine,"heldBits",new uint[(capacity+15)/16]);Set(engine,"heldDirtyMin",int.MaxValue);Set(engine,"heldDirtyMax",-1);
    Set(engine,"boxes",Array.CreateInstance(boxType,capacity));Set(engine,"applyQueue",new int[capacity]);Set(engine,"slots",Array.CreateInstance(slotType,3));Set(engine,"deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));return engine;
}
// Two bits per lane: bit 2*(index&15) of word index>>4 is the held bit (bit +1 is the hidden bit).
void Held(object target,int index,bool expected,string label,bool dirty=false)
{
    uint word=((uint[])Get(target,"heldBits"))[index>>4];bool observed=(word&(1u<<((index&15)*2)))!=0;
    Check(observed==expected,label+" held bit expected "+expected+" observed "+observed+" word="+word);
    if(dirty)Check((int)Get(target,"heldDirtyMin")<=index/16&&(int)Get(target,"heldDirtyMax")>=index/16,label+" dirty word "+(index/16)+" observed "+Get(target,"heldDirtyMin")+".."+Get(target,"heldDirtyMax"));
}
var engine=Engine(8);var host=Get(engine,"host");Set(host,"StableQueries",Config(3));
var go=Cube("HiZ startup action reapplication");var r=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);
var entries=(System.Collections.IList)Get(engine,"entries");var e=entries[0];var pc=Get(engine,"pc");
r.enabled=false;((HashSet<Renderer>)Get(pc,"startupHidden")).Add(r);Set(e,"startupCandidate",true);Call(engine,"SeedStartupVisibility",0);
Call(engine,"EnsureClassificationCache");var cache=Get(engine,"deltaCache");Call(cache,"PrimeOutside");Set(e,"lastState",(byte)3);
int token=0;
void Packet(byte state,bool retained=false)
{
    if(!retained){var s=Activator.CreateInstance(slotType,true);Set(s,"token",++token);Set(s,"data",new uint[]{0,0,0,0,state,0});Set(s,"queryProjection",Matrix4x4.identity);Call(engine,"SnapshotCoverage",s);Set(engine,"retained",s);}
    Set(engine,"budgetFrame",-1);Call(engine,"ConsumeRetained","");
}
void Phases()
{
    double D(string n)=>(double)Get(engine,n);double sum=D("DecodeSetupMs")+D("PackedScanMs")+D("ClassificationMs")+D("ConfirmationMs")+D("DiagnosticDecodeMs");
    Check(sum>=0&&sum<=D("DecodeMs")+.02,"decode phase timings are nonnegative children of inclusive decode");
    Check(D("RestoreMs")+D("HideApplyMs")<=D("ApplyMs")+.02,"restore and hide timings are children of inclusive apply");
}
var otherObject=new GameObject("HiZ action other camera");var other=otherObject.AddComponent<Camera>();other.enabled=false;
try
{
    // Old code loses Action during ResetClassification while retaining Owned.
    // First raw0/raw2 then XOR against zero and never reach Restore: these cases
    // must reveal without any intervening occluded packet or forced invalidation.
    foreach(bool keepShadows in new[]{false,true})
    foreach(byte firstState in new byte[]{0,2,3,1})
    {
        const int seededCount=5; // Full word plus a partial tail; every lane must classify.
        var resetEngine=Engine(seededCount);var resetHost=Get(resetEngine,"host");
        var seededRenderers=new List<MeshRenderer>();var seededEntries=new List<object>();
        try
        {
            Set(resetHost,"KeepShadows",Config(keepShadows));Set(resetHost,"StableQueries",Config(3));
            var resetPc=Get(resetEngine,"pc");var resetEntries=(System.Collections.IList)Get(resetEngine,"entries");
            for(int index=0;index<seededCount;index++)
            {
                var seededObject=Cube("HiZ cadence-reset startup "+keepShadows+" raw"+firstState+" lane"+index);var seededRenderer=seededObject.GetComponent<MeshRenderer>();
                seededRenderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
                Call(resetEngine,"AddCandidate",seededRenderer,seededObject.GetComponent<MeshFilter>(),seededRenderer.sharedMaterials);
                seededRenderer.enabled=false;seededRenderer.forceRenderingOff=true;
                ((HashSet<Renderer>)Get(resetPc,"startupHidden")).Add(seededRenderer);
                var seededEntry=resetEntries[index];Set(seededEntry,"startupCandidate",true);Call(resetEngine,"SeedStartupVisibility",index);
                seededRenderers.Add(seededRenderer);seededEntries.Add(seededEntry);
            }
            Call(resetEngine,"EnsureClassificationCache");var resetCache=Get(resetEngine,"deltaCache");Call(resetCache,"PrimeOutside");
            foreach(var seededEntry in seededEntries)Set(seededEntry,"lastState",(byte)3);
            bool Hidden(MeshRenderer renderer)=>!renderer.enabled||renderer.forceRenderingOff||renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
            bool Drawn(MeshRenderer renderer)=>renderer.enabled&&!renderer.forceRenderingOff&&renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On;
            Check(seededEntries.All(entry=>(bool)Get(entry,"owned"))&&seededRenderers.All(Hidden),"production startup seeding owns actual hidden flags, shadows="+keepShadows);
            for(int index=0;index<seededCount;index++)Held(resetEngine,index,true,"startup seeded lane "+index+" shadows="+keepShadows);
            var cadenceType=a.GetType("FuckThisCulling.QueryCadence");var cadence=Empty(generic.MakeGenericType(cadenceType));Set(cadence,"_typedValue",Enum.ToObject(cadenceType,3));Set(resetHost,"Cadence",cadence);
            Set(resetEngine,"queryInterval",1);Set(resetEngine,"compactWords",6);long cutoverWrites=(long)Get(resetEngine,"StateWrites");
            Call(resetEngine,"SyncQueryCadence");
            Check((int)Get(resetEngine,"queryInterval")==3&&(bool)Get(resetEngine,"classificationInvalid")&&seededEntries.All(entry=>(bool)Get(entry,"owned"))&&(long)Get(resetEngine,"StateWrites")==cutoverWrites,"N1-to-N3 cutover invalidates classification without restoring startup ownership");
            void ResetPacket(byte raw)
            {
                var resetSlot=Activator.CreateInstance(slotType,true);Set(resetSlot,"token",++token);Set(resetSlot,"data",new uint[]{0,0,0,0,(uint)raw*0x01010101u,raw});Set(resetSlot,"queryProjection",Matrix4x4.identity);
                Call(resetEngine,"SnapshotCoverage",resetSlot);Set(resetEngine,"retained",resetSlot);Set(resetEngine,"budgetFrame",-1);Call(resetEngine,"ConsumeRetained","");
            }
            ResetPacket(firstState);
            Check((long)Get(resetEngine,"ClassificationResets")==1&&!(bool)Get(resetEngine,"classificationInvalid")&&(int)resetCache.GetType().GetProperty("LastForcedWords",flags).GetValue(resetCache,null)==0,"first packet uses production ConsumeData classification reset, not forced lane repair");
            Check((int)Get(resetEngine,"ActionableRenderers")==seededCount,"every eligible lane receives its first complete classification after reset");
            if(firstState==0||firstState==2)
            {
                Check(seededRenderers.All(Drawn)&&seededEntries.All(entry=>!(bool)Get(entry,"owned"))&&(int)Get(resetEngine,"LastNewRestores")==seededCount,"first visible/uncertain packet restores native flags and shadow mode without an occluded packet");
                for(int index=0;index<seededCount;index++)Held(resetEngine,index,false,"first visible/uncertain lane "+index+" state="+firstState);
            }
            else
            {
                Check(seededRenderers.All(Hidden)&&seededEntries.All(entry=>(bool)Get(entry,"owned")&&(bool)Get(entry,"desired")&&(bool)Get(entry,"admitted"))&&(long)Get(resetEngine,"StateWrites")==cutoverWrites,"first outside/occluded packet preserves held startup ownership and reapplication metadata");
                ResetPacket(0);Check(seededRenderers.All(Drawn)&&seededEntries.All(entry=>!(bool)Get(entry,"owned")),"visible packet following first outside/occluded packet releases startup ownership");
                for(int index=0;index<seededCount;index++)Held(resetEngine,index,false,"visible after held startup lane "+index+" state="+firstState);
            }
            long stableWrites=(long)Get(resetEngine,"StateWrites");ResetPacket(0);ResetPacket(0);
            Check(seededRenderers.All(Drawn)&&seededEntries.All(entry=>!(bool)Get(entry,"owned"))&&(long)Get(resetEngine,"StateWrites")==stableWrites&&(int)Get(resetEngine,"ActionableRenderers")==0,"repeated visible packets require no additional native writes");
        }
        finally{Call(resetEngine,"RestoreAll");}
    }
    Packet(1);Check((bool)Get(e,"owned")&&(bool)Get(e,"desired")&&(bool)Get(e,"admitted"),"startup-owned unchanged occlusion retains reapplication metadata");
    Check((int)Get(engine,"ChangedRenderers")==1&&(int)Get(engine,"ActionableRenderers")==0,"startup raw outside-to-occluded skips renderer bookkeeping");Phases();
    Call(engine,"OtherCamera",other);Check(!(bool)Get(e,"owned")&&r.enabled&&!r.forceRenderingOff,"other camera receives restored startup geometry");
    Packet(1);Check((bool)Get(e,"owned")&&r.forceRenderingOff,"unchanged raw occlusion reapplies startup ownership after other-camera restoration");Phases();
    long writes=(long)Get(engine,"StateWrites");Packet(3);Check((bool)Get(e,"owned")&&(bool)Get(e,"desired")&&(int)Get(engine,"ActionableRenderers")==0&&(long)Get(engine,"StateWrites")==writes,"owned outside changes retain native state and metadata without entry work");
    Held(engine,0,true,"owned outside preserves held bit");
    Call(cache,"Invalidate",0);Packet(3);Check((bool)Get(e,"owned")&&(bool)Get(e,"desired")&&(bool)Get(e,"admitted"),"forced outside revisit preserves held reapplication metadata");
    Call(engine,"OtherCamera",other);Packet(3);Check(!(bool)Get(e,"owned")&&!r.forceRenderingOff&&!(bool)Get(e,"desired"),"outside raw state cannot cause a new hide after restore");
    Held(engine,0,false,"outside after restore clears held bit");
    Set(engine,"heldDirtyMin",int.MaxValue);Set(engine,"heldDirtyMax",-1);
    Packet(1);Check(!(bool)Get(e,"owned")&&(bool)Get(e,"desired"),"first occluded classification starts desired proof without ownership");Held(engine,0,true,"occluded proof sets held bit",true);
    Packet(1);Check(!r.forceRenderingOff,"reentering unowned candidate still needs fresh confirmation");Held(engine,0,true,"occluded proof keeps held bit");
    Packet(1);Check(r.forceRenderingOff,"confirmed reentry hides normally");Held(engine,0,true,"owned hide keeps held bit");
    Set(engine,"heldDirtyMin",int.MaxValue);Set(engine,"heldDirtyMax",-1);
    Packet(0);Check(!r.forceRenderingOff&&(int)Get(engine,"ActionableRenderers")==1,"visible result immediately releases owned suppression");Held(engine,0,false,"visible restore clears held bit",true);
    Packet(2);Check((byte)Call(cache,"GetRawState",0)==2&&(int)Get(engine,"ChangedRenderers")==1&&(int)Get(engine,"ActionableRenderers")==0&&!r.forceRenderingOff,"visible-to-uncertain raw update requires no renderer action");
    Packet(1);Packet(1);Packet(1);Set(Get(host,"debugSetting"),"_typedValue",true);Packet(1);
    Check(!r.forceRenderingOff&&(double)Get(engine,"RestoreMs")>0,"debug restoration is recorded as restore time");Phases();Set(Get(host,"debugSetting"),"_typedValue",false);
    Packet(1);Call(engine,"ClearConsumerPhases");Packet(1,true);
    Check((double)Get(engine,"PackedScanMs")==0&&(double)Get(engine,"ClassificationMs")==0,"retained-token application reports no fictitious scan or classification phase");Phases();
    var slot=Get(engine,"retained");Set(slot,"token",++token);Call(engine,"SnapshotCoverage",slot);Set(engine,"expiryFrame",-1);Call(engine,"ConsumeRetained","age");
    Check((double)Get(engine,"RestoreMs")>0&&!(bool)Get(e,"owned"),"expiry restoration survives phase reset and is attributed to restore");Phases();
    Packet(1);Call(engine,"ConsumeRetained","generation");Check((double)Get(engine,"RestoreMs")>0,"structural fault restoration is timed");Phases();
    string result="CLASSIFICATION_ACTIONS_CPU_PASS checks="+checks+"; startup N1-to-N3 classification reset: first visible/uncertain reveal, first outside/occluded ownership, following visible reveal, repeated-visible no writes, full word/partial tail and native flag/shadow restoration; held-mask desired proof/owned hold/visible clear and dirty-word bounds (GPU upload/reset not exercised); startup reapply, owned frustum-only changes, forced outside metadata, outside new-hide refusal, fresh proof, visible/uncertain actions and phase attribution including debug/expiry/fault/cached token. Native renderer flags tested; CPU full-scan only, no frame/GPU claim.";
    System.IO.File.WriteAllText("@@OUT@@/classification-actions-cpu.txt",result);return result;
}
finally{Call(engine,"RestoreAll");foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);Object.DestroyImmediate(otherObject);}
