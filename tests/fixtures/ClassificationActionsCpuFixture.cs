// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);var modPaths=a.GetType("FuckThisCulling.ModPaths",true);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Classification actions fixture: "+why);}
var objects=new List<GameObject>();
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the CPU paths read through a null fallback.
    var settings=KitSettings(a,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("KeepShadows",false),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("StartupHideWarmupSeconds",0f),("StaticBoundsPadding",-1f),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("PreservedShadowMinDiameter",0f));
    KitSet(modPaths,"_pluginDir","@@OUT@@/coverage-trace-fixture");
    return KitEngine(a,capacity,settings,KitHost(a,null,"D"),null);
}
// Two bits per lane: bit 2*(index&15) of word index>>4 is the held bit (bit +1 is the hidden bit).
void Held(object target,int index,bool expected,string label,bool dirty=false)
{
    uint word=((uint[])KitGet(target,"_heldBits"))[index>>4];bool observed=(word&(1u<<((index&15)*2)))!=0;
    Check(observed==expected,label+" held bit expected "+expected+" observed "+observed+" word="+word);
    if(dirty)Check((int)KitGet(target,"_heldDirtyMin")<=index/16&&(int)KitGet(target,"_heldDirtyMax")>=index/16,label+" dirty word "+(index/16)+" observed "+KitGet(target,"_heldDirtyMin")+".."+KitGet(target,"_heldDirtyMax"));
}
var engine=Engine(8);var cfg=KitSettingsOf(engine);KitSet(KitGet(cfg,"StableQueries"),"_typedValue",3);
var go=Cube("HiZ startup action reapplication");var r=go.GetComponent<MeshRenderer>();KitAddCandidate(engine,r);
var entries=(System.Collections.IList)KitGet(engine,"_entries");var e=entries[0];var pc=KitGet(engine,"_pc");
r.enabled=false;((HashSet<Renderer>)KitGet(pc,"_startupHidden")).Add(r);KitSet(e,"startupCandidate",true);KitCall(engine,"SeedStartupVisibility",0);
KitCall(engine,"EnsureClassificationCache");var cache=KitGet(engine,"_deltaCache");KitCall(cache,"PrimeOutside");KitSet(e,"lastState",(byte)3);
int token=0;
void Packet(byte state,bool retained=false)
{
    if(!retained){var s=KitNew(engine,"Slot");KitSet(s,"token",++token);KitSet(s,"data",new uint[]{0,0,0,0,state,0});KitSet(s,"queryProjection",Matrix4x4.identity);KitCall(engine,"SnapshotCoverage",s);KitSet(engine,"_retained",s);}
    KitSet(engine,"_budgetFrame",-1);KitCall(engine,"ConsumeRetained","");
}
void Phases()
{
    double D(string n)=>(double)KitGet(engine,n);double sum=D("DecodeSetupMs")+D("PackedScanMs")+D("ClassificationMs")+D("ConfirmationMs")+D("DiagnosticDecodeMs");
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
        var resetEngine=Engine(seededCount);var resetCfg=KitSettingsOf(resetEngine);
        var seededRenderers=new List<MeshRenderer>();var seededEntries=new List<object>();
        try
        {
            KitSet(KitGet(resetCfg,"KeepShadows"),"_typedValue",keepShadows);KitSet(KitGet(resetCfg,"StableQueries"),"_typedValue",3);
            var resetPc=KitGet(resetEngine,"_pc");var resetEntries=(System.Collections.IList)KitGet(resetEngine,"_entries");
            for(int index=0;index<seededCount;index++)
            {
                var seededObject=Cube("HiZ cadence-reset startup "+keepShadows+" raw"+firstState+" lane"+index);var seededRenderer=seededObject.GetComponent<MeshRenderer>();
                seededRenderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
                KitCall(resetEngine,"AddCandidate",seededRenderer,seededObject.GetComponent<MeshFilter>(),seededRenderer.sharedMaterials);
                seededRenderer.enabled=false;seededRenderer.forceRenderingOff=true;
                ((HashSet<Renderer>)KitGet(resetPc,"_startupHidden")).Add(seededRenderer);
                var seededEntry=resetEntries[index];KitSet(seededEntry,"startupCandidate",true);KitCall(resetEngine,"SeedStartupVisibility",index);
                seededRenderers.Add(seededRenderer);seededEntries.Add(seededEntry);
            }
            KitCall(resetEngine,"EnsureClassificationCache");var resetCache=KitGet(resetEngine,"_deltaCache");KitCall(resetCache,"PrimeOutside");
            foreach(var seededEntry in seededEntries)KitSet(seededEntry,"lastState",(byte)3);
            bool Hidden(MeshRenderer renderer)=>!renderer.enabled||renderer.forceRenderingOff||renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
            bool Drawn(MeshRenderer renderer)=>renderer.enabled&&!renderer.forceRenderingOff&&renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On;
            Check(seededEntries.All(entry=>(bool)KitGet(entry,"owned"))&&seededRenderers.All(Hidden),"production startup seeding owns actual hidden flags, shadows="+keepShadows);
            for(int index=0;index<seededCount;index++)Held(resetEngine,index,true,"startup seeded lane "+index+" shadows="+keepShadows);
            KitSet(resetEngine,"_compactWords",6);long cutoverWrites=(long)KitGet(resetEngine,"StateWrites");
            // Packet-generation discard (decal policy edit, camera/ownership rebuild): the same production trigger the removed cadence cutover used.
            KitCall(resetEngine,"DiscardPacketGeneration",true);
            Check((bool)KitGet(resetEngine,"_classificationInvalid")&&seededEntries.All(entry=>(bool)KitGet(entry,"owned"))&&(long)KitGet(resetEngine,"StateWrites")==cutoverWrites,"packet-generation discard invalidates classification without restoring startup ownership");
            void ResetPacket(byte raw)
            {
                var resetSlot=KitNew(resetEngine,"Slot");KitSet(resetSlot,"token",++token);KitSet(resetSlot,"data",new uint[]{0,0,0,0,(uint)raw*0x01010101u,raw});KitSet(resetSlot,"queryProjection",Matrix4x4.identity);
                KitCall(resetEngine,"SnapshotCoverage",resetSlot);KitSet(resetEngine,"_retained",resetSlot);KitSet(resetEngine,"_budgetFrame",-1);KitCall(resetEngine,"ConsumeRetained","");
            }
            ResetPacket(firstState);
            Check((long)KitGet(resetEngine,"ClassificationResets")==1&&!(bool)KitGet(resetEngine,"_classificationInvalid")&&(int)resetCache.GetType().GetProperty("LastForcedWords",flags).GetValue(resetCache,null)==0,"first packet uses production ConsumeData classification reset, not forced lane repair");
            Check((int)KitGet(resetEngine,"ActionableRenderers")==seededCount,"every eligible lane receives its first complete classification after reset");
            if(firstState==0||firstState==2)
            {
                Check(seededRenderers.All(Drawn)&&seededEntries.All(entry=>!(bool)KitGet(entry,"owned"))&&(int)KitGet(resetEngine,"LastNewRestores")==seededCount,"first visible/uncertain packet restores native flags and shadow mode without an occluded packet");
                for(int index=0;index<seededCount;index++)Held(resetEngine,index,false,"first visible/uncertain lane "+index+" state="+firstState);
            }
            else
            {
                Check(seededRenderers.All(Hidden)&&seededEntries.All(entry=>(bool)KitGet(entry,"owned")&&(bool)KitGet(entry,"desired")&&(bool)KitGet(entry,"admitted"))&&(long)KitGet(resetEngine,"StateWrites")==cutoverWrites,"first outside/occluded packet preserves held startup ownership and reapplication metadata");
                ResetPacket(0);Check(seededRenderers.All(Drawn)&&seededEntries.All(entry=>!(bool)KitGet(entry,"owned")),"visible packet following first outside/occluded packet releases startup ownership");
                for(int index=0;index<seededCount;index++)Held(resetEngine,index,false,"visible after held startup lane "+index+" state="+firstState);
            }
            long stableWrites=(long)KitGet(resetEngine,"StateWrites");ResetPacket(0);ResetPacket(0);
            Check(seededRenderers.All(Drawn)&&seededEntries.All(entry=>!(bool)KitGet(entry,"owned"))&&(long)KitGet(resetEngine,"StateWrites")==stableWrites&&(int)KitGet(resetEngine,"ActionableRenderers")==0,"repeated visible packets require no additional native writes");
        }
        finally{KitRestoreAll(resetEngine);}
    }
    Packet(1);Check((bool)KitGet(e,"owned")&&(bool)KitGet(e,"desired")&&(bool)KitGet(e,"admitted"),"startup-owned unchanged occlusion retains reapplication metadata");
    Check((int)KitGet(engine,"ChangedRenderers")==1&&(int)KitGet(engine,"ActionableRenderers")==0,"startup raw outside-to-occluded skips renderer bookkeeping");Phases();
    KitCall(engine,"OtherCamera",other);Check(!(bool)KitGet(e,"owned")&&r.enabled&&!r.forceRenderingOff,"other camera receives restored startup geometry");
    Packet(1);Check((bool)KitGet(e,"owned")&&r.forceRenderingOff,"unchanged raw occlusion reapplies startup ownership after other-camera restoration");Phases();
    long writes=(long)KitGet(engine,"StateWrites");Packet(3);Check((bool)KitGet(e,"owned")&&(bool)KitGet(e,"desired")&&(int)KitGet(engine,"ActionableRenderers")==0&&(long)KitGet(engine,"StateWrites")==writes,"owned outside changes retain native state and metadata without entry work");
    Held(engine,0,true,"owned outside preserves held bit");
    KitCall(cache,"Invalidate",0);Packet(3);Check((bool)KitGet(e,"owned")&&(bool)KitGet(e,"desired")&&(bool)KitGet(e,"admitted"),"forced outside revisit preserves held reapplication metadata");
    KitCall(engine,"OtherCamera",other);Packet(3);Check(!(bool)KitGet(e,"owned")&&!r.forceRenderingOff&&!(bool)KitGet(e,"desired"),"outside raw state cannot cause a new hide after restore");
    Held(engine,0,false,"outside after restore clears held bit");
    KitSet(engine,"_heldDirtyMin",int.MaxValue);KitSet(engine,"_heldDirtyMax",-1);
    Packet(1);Check(!(bool)KitGet(e,"owned")&&(bool)KitGet(e,"desired"),"first occluded classification starts desired proof without ownership");Held(engine,0,true,"occluded proof sets held bit",true);
    Packet(1);Check(!r.forceRenderingOff,"reentering unowned candidate still needs fresh confirmation");Held(engine,0,true,"occluded proof keeps held bit");
    Packet(1);Check(r.forceRenderingOff,"confirmed reentry hides normally");Held(engine,0,true,"owned hide keeps held bit");
    KitSet(engine,"_heldDirtyMin",int.MaxValue);KitSet(engine,"_heldDirtyMax",-1);
    Packet(0);Check(!r.forceRenderingOff&&(int)KitGet(engine,"ActionableRenderers")==1,"visible result immediately releases owned suppression");Held(engine,0,false,"visible restore clears held bit",true);
    Packet(2);Check((byte)KitCall(cache,"GetRawState",0)==2&&(int)KitGet(engine,"ChangedRenderers")==1&&(int)KitGet(engine,"ActionableRenderers")==0&&!r.forceRenderingOff,"visible-to-uncertain raw update requires no renderer action");
    // The engine reads debug visibility from the host (HiZController.DebugVisible mirrors the setting in production); the fixture host carries it directly.
    Packet(1);Packet(1);Packet(1);KitSet(KitHostOf(engine),"DebugVisible",true);Packet(1);
    Check(!r.forceRenderingOff&&(double)KitGet(engine,"RestoreMs")>0,"debug restoration is recorded as restore time");Phases();KitSet(KitHostOf(engine),"DebugVisible",false);
    Packet(1);KitCall(engine,"ClearConsumerPhases");Packet(1,true);
    Check((double)KitGet(engine,"PackedScanMs")==0&&(double)KitGet(engine,"ClassificationMs")==0,"retained-token application reports no fictitious scan or classification phase");Phases();
    var slot=KitGet(engine,"_retained");KitSet(slot,"token",++token);KitCall(engine,"SnapshotCoverage",slot);KitSet(engine,"_expiryFrame",-1);KitCall(engine,"ConsumeRetained","age");
    Check((double)KitGet(engine,"RestoreMs")>0&&!(bool)KitGet(e,"owned"),"expiry restoration survives phase reset and is attributed to restore");Phases();
    Packet(1);KitCall(engine,"ConsumeRetained","generation");Check((double)KitGet(engine,"RestoreMs")>0,"structural fault restoration is timed");Phases();
    string result="CLASSIFICATION_ACTIONS_CPU_PASS checks="+checks+"; startup N1-to-N3 classification reset: first visible/uncertain reveal, first outside/occluded ownership, following visible reveal, repeated-visible no writes, full word/partial tail and native flag/shadow restoration; held-mask desired proof/owned hold/visible clear and dirty-word bounds (GPU upload/reset not exercised); startup reapply, owned frustum-only changes, forced outside metadata, outside new-hide refusal, fresh proof, visible/uncertain actions and phase attribution including debug/expiry/fault/cached token. Native renderer flags tested; CPU full-scan only, no frame/GPU claim.";
    System.IO.File.WriteAllText("@@OUT@@/classification-actions-cpu.txt",result);return result;
}
finally{KitRestoreAll(engine);KitSet(modPaths,"_pluginDir",null);foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);Object.DestroyImmediate(otherObject);}
