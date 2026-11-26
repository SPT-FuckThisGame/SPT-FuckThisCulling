// Run through Invoke-Bridge.ps1 after building the candidate DLL. CPU/native flags only:
// no camera render, scene stepping, GPU dispatch, readback or timing/performance claim.
bool wasPaused=EditorApplication.isPaused;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
int checks=0,token=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Engine native: "+why);}
var objects=new List<GameObject>();var engines=new List<object>();
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
var cameraObject=new GameObject("HiZ engine CPU camera");objects.Add(cameraObject);var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;
const int capacity=520,packedWords=130;
int[] indices={0,128,256,384};
// Retired, empty registry slots up to the given count, so the next registration lands at that slot (an unregistered lane has no valid box).
void Pad(object engine,int until)
{
    var registry=KitRegistry(engine);
    while((int)KitGet(registry,"Count")<until){int slot=KitInjectEntry(engine,null,0);KitCall(registry,"MarkRetired",slot);KitCall(KitBoxes(engine),"SetValid",slot,0u);}
}
long Stat(object engine,string name)=>KitStat(KitOwner(engine,name),name);
object Engine()
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the consume/registry paths read to the former fallbacks.
    var settings=KitSettings(assembly,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("PreservedShadowRadius",0f),("CoverJitterCycle",false),("StableQueries",2),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("MaxAge",6),("MotionDistance",1f),("MotionAngle",10f),("DepthBias",.001f),("StaticBoundsPadding",-1f),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("PreservedShadowMinDiameter",0f));
    var engine=KitEngine(assembly,capacity,settings,KitHost(assembly,null,"D"),null);engines.Add(engine);
    // The kit sets the mask to -1, leaves the camera unset and binds the PC detail hooks; this fixture always ran with the camera mask, the sizes and no hooks.
    KitUnbindGateObserver(engine);KitSet(engine,"_camera",camera);KitSet(KitPipeline(engine),"_mask",camera.cullingMask);KitSet(KitPipeline(engine),"_width",camera.pixelWidth);KitSet(KitPipeline(engine),"_height",camera.pixelHeight);
    KitCall(KitCandidates(engine),"ResetConfirmation");KitSet(KitConsumer(engine),"_lastConsumed",-1);KitSet(KitConfirmation(engine),"_admissionToken",-1);KitSet(KitDecoder(engine),"_lastDecodedToken",-1);KitSet(KitPipeline(engine),"_compactWords",4+packedWords);KitSet(KitPipeline(engine),"_dirtyMaskWords",(packedWords+31)/32);KitSet(KitPipeline(engine),"_words",4+packedWords+1+(packedWords+31)/32);
    foreach(int index in indices)
    {
        Pad(engine,index);
        KitAddCandidate(engine,Cube("HiZ engine index"+index).GetComponent<MeshRenderer>());
    }
    return engine;
}
// One whole packet in the production layout: header, packed lanes, predecessor token and GPU dirty-word mask.
object Packet(object engine,byte raw=1,int visibleIndex=-1,int age=0)
{
    var slot=KitNewQuerySlot(engine);var data=new uint[(int)KitGet(KitPipeline(engine),"_words")];for(int w=4;w<4+packedWords;w++)data[w]=0x03030303u;
    foreach(int i in indices){int local=4+i/4;data[local]=(data[local]&~255u)|(i==visibleIndex?0u:raw);}
    KitSet(slot,"token",++token);KitSet(slot,"generation",KitGeneration(engine));KitSet(slot,"frame",Time.frameCount-age);KitSet(slot,"sourceBoxCount",385);KitSet(slot,"data",data);KitSet(slot,"position",camera.transform.position);KitSet(slot,"rotation",camera.transform.rotation);KitSet(slot,"projection",camera.projectionMatrix);KitSet(slot,"queryProjection",camera.projectionMatrix);KitSnapshotCoverage(engine,slot);return slot;
}
void Consume(object engine,object slot,string reason=null)
{
    KitSet(engine,"_retained",slot);KitSet(KitScheduler(engine),"_budgetFrame",-1);if(reason==null)reason=KitStale(engine,slot,camera);KitCallAny(engine,"ConsumeRetained",reason);
}
// Every registered renderer lane gets raw, except the lanes of the registry's 128-lane group onlyGroup, which get raw 1 (occluded).
object WavePacket(object engine,byte raw,int onlyGroup=-1)
{
    var slot=Packet(engine);int memberCount=(int)KitGet(KitRegistry(engine),"Count");KitSet(slot,"sourceBoxCount",memberCount);var data=(uint[])KitGet(slot,"data");
    for(int index=0;index<memberCount;index++)if(KitRenderer(engine,index)!=null)
    {
        byte laneRaw=onlyGroup<0||index/128==onlyGroup?raw:(byte)1;
        int shift=(index&3)*8;data[4+index/4]=(data[4+index/4]&~(255u<<shift))|((uint)laneRaw<<shift);
    }
    return slot;
}
try
{
    EditorApplication.isPaused=true;
    {
        var engine=Engine();long before=0;
        for(int cycle=1;cycle<=2;cycle++)
        {
            before=KitConfirmationClock(engine);
            var slot=Packet(engine);Consume(engine,slot);
            Check(KitConfirmationClock(engine)==before+1,"every query advances confirmation exactly once");
            long clock=KitConfirmationClock(engine);Consume(engine,slot);Check(KitConfirmationClock(engine)==clock,"a retained packet never adds evidence");
        }
        Check(indices.All(i=>KitRenderer(engine,i).forceRenderingOff),"two full sources hide actual native renderers");
        var reveal=Packet(engine,1,0);KitSet(KitSettingsOf(engine),"HideBudget._typedValue",0);Consume(engine,reveal);
        Check(!KitRenderer(engine,0).forceRenderingOff&&indices.Skip(1).All(i=>KitRenderer(engine,i).forceRenderingOff),"local visible lane reveals immediately without hide budget");KitSet(KitSettingsOf(engine),"HideBudget._typedValue",256);
        // Real Stale age gate: the source frame, not the dispatch frame, enforces the effective age limit.
        const int ageLimit=6; // MaxAge configured in Engine()
        before=KitConfirmationClock(engine);Consume(engine,Packet(engine,1,-1,ageLimit+1));
        Check(KitConfirmationClock(engine)==before&&!(bool)KitGet(KitConfirmation(engine),"_validConfirmationSample"),"source frame, not dispatch frame, enforces the MaxAge limit "+ageLimit);
        // Geometry revocation recorded on a captured packet guards that lane with uncertainty and restores native ownership.
        int moved=indices[3];var old=Packet(engine);KitCall(KitLifecycle(engine),"Invalidate",moved);KitPacketInvalidated(engine,old).Add(moved);Consume(engine,old);
        Check(!KitRenderer(engine,moved).forceRenderingOff&&(((uint[])KitGet(old,"data"))[4+moved/4]&255u)==90u,"local guard rewrites only the matching lane and restores native ownership");
        // A renderer registered after the capture cannot borrow the packet's reserved lanes as occlusion proof.
        Pad(engine,512);
        var pending=Packet(engine);var slots=(Array)KitGet(KitPipeline(engine),"_slots");slots.SetValue(pending,0);
        var lateObject=Cube("HiZ engine late membership");var lateRenderer=lateObject.GetComponent<MeshRenderer>();KitAddCandidate(engine,lateRenderer);
        Check(KitPacketInvalidated(engine,pending).Contains(512),"late registry membership revokes the captured packet");
        var lateData=(uint[])KitGet(pending,"data");lateData[4+128]=(lateData[4+128]&~255u)|1u;Consume(engine,pending);
        Check(!lateRenderer.forceRenderingOff&&(lateData[4+128]&255u)==90u,"post-capture entry cannot borrow reserved GPU lanes as valid occlusion proof");
        Array.Clear(slots,0,slots.Length);
        // New source membership beneath an inactive player invalidates held geometry natively.
        var player=new GameObject("HiZ engine inactive player");objects.Add(player);player.SetActive(false);player.AddComponent<EFT.Player>();KitRenderer(engine,128).transform.SetParent(player.transform,true);KitCall(KitGet(KitLifecycle(engine),"_refresh"),"RejectPlayerAncestry",128);
        Check(!KitRenderer(engine,128).forceRenderingOff,"player reparent restores actual renderer flags");
        var frozenCandidate=Packet(engine);Consume(engine,frozenCandidate);long writes=Stat(engine,"StateWrites");string frozen=(string)KitCall(engine,"ToggleFreeze");Check((bool)KitGet(engine,"Frozen")&&Stat(engine,"StateWrites")==writes,"freeze preserves actual applied state");KitCall(engine,"ToggleFreeze");Check(!(bool)KitGet(engine,"Frozen"),"resume discards the old generation");
        KitRestoreAll(engine);
    }
    {
        var engine=Engine();var cfg=KitSettingsOf(engine);KitSet(cfg,"StableQueries._typedValue",1);KitSet(cfg,"HideBudget._typedValue",0);
        for(int n=0;n<64;n++)KitAddCandidate(engine,Cube("HiZ engine mature wave item"+n).GetComponent<MeshRenderer>());
        Consume(engine,WavePacket(engine,1));
        const int population=68;Check(KitWaitingCount(engine)==population&&KitOwnedCount(engine)==0,"large source maturity waits while configured budget is zero");
        KitSet(cfg,"HideBudget._typedValue",16);const int cap=16;
        Check((int)KitGet(KitScheduler(engine),"EffectiveHideBudget")==cap,"effective nonurgent cap is the configured hide budget");
        for(int frame=0;frame<80&&KitOwnedCount(engine)<population;frame++)
        {
            KitSet(KitScheduler(engine),"_budgetFrame",-1);long before=Stat(engine,"HideTransitions");KitPump(engine,false);
            Check(Stat(engine,"HideTransitions")-before<=cap&&(int)KitGet(KitConfirmation(engine),"_confirmationAdmissions")<=cap&&(int)KitGet(KitScheduler(engine),"_hideAttempts")<=cap,"mature admission and actual native hide attempts share the per-frame cap");
            long writes=Stat(engine,"StateWrites");KitPump(engine,false);Check(Stat(engine,"StateWrites")==writes,"second pump in the same simulated frame cannot double the cap");
        }
        Check(KitOwnedCount(engine)==population,"budgeted native maturity drains fully on subsequent simulated frames");
        KitRestoreAll(engine);KitSet(KitScheduler(engine),"_budgetFrame",-1);long hides=Stat(engine,"HideTransitions");KitPump(engine,false);
        Check(Stat(engine,"HideTransitions")-hides==cap&&KitPendingCount(engine)==population-cap,"already-admitted desired reapplication is separately bounded at the hide-attempt cap");
        for(int frame=0;frame<80&&KitOwnedCount(engine)<population;frame++){KitSet(KitScheduler(engine),"_budgetFrame",-1);KitPump(engine,false);}
        Check(KitOwnedCount(engine)==population,"budgeted desired reapplication drains without a fresh packet");
        // Reveal ONLY global group3: index384 plus appended385..448 (65); keep group0/1 occluded.
        KitSet(cfg,"HideBudget._typedValue",0);long restores=Stat(engine,"RestoreTransitions");Consume(engine,WavePacket(engine,0,3));
        Check(Stat(engine,"RestoreTransitions")-restores==65&&Stat(engine,"LastNewRestores")==65&&indices.Take(3).All(i=>KitRenderer(engine,i).forceRenderingOff),"crowded visible group restores all 65 native renderers immediately despite zero nonurgent budget");
        KitRestoreAll(engine);
    }
    var result="STAGED_ENGINE_NATIVE_PASS checks="+checks+"; actual ConsumeRetained over whole packets with the production mask layout, classification/native flags, once-per-query proof, retained pumping, age fail-open, captured-packet revocation and late membership, reparent, freeze/generation; mature-wave admission/hide-attempt caps, same-frame budget sharing, draining and 65-renderer urgent reveal without a nonurgent cap. CPU/native only; no GPU or performance acceptance.";
    string evidence="@@OUT@@/staged-engine-native-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")+"-"+Guid.NewGuid().ToString("N")+".txt";
    System.IO.File.WriteAllText(evidence,result);return result+";artifact="+evidence;
}
finally
{
    try{foreach(var engine in engines)KitRestoreAll(engine);}
    finally
    {
        try{foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);}
        finally{EditorApplication.isPaused=wasPaused;}
    }
}
