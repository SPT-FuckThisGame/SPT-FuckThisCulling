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
object Engine()
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the consume/registry paths read to the former fallbacks.
    var settings=KitSettings(assembly,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("KeepShadows",false),("CoverJitterCycle",false),("StableQueries",2),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("MaxAge",6),("MotionDistance",1f),("MotionAngle",10f),("DepthBias",.001f),("StaticBoundsPadding",-1f),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("PreservedShadowMinDiameter",0f));
    var engine=KitEngine(assembly,capacity,settings,KitHost(assembly,null,"D"),null);engines.Add(engine);
    // The kit sets the mask to -1, leaves the camera unset and binds the PC detail hooks; this fixture always ran with the camera mask, the sizes and no hooks.
    KitCall(engine,"UnbindPcDetailHooks");KitSet(engine,"_camera",camera);KitSet(engine,"_mask",camera.cullingMask);KitSet(engine,"_width",camera.pixelWidth);KitSet(engine,"_height",camera.pixelHeight);
    KitSet(engine,"_confirmationHead",-1);KitSet(engine,"_confirmationTail",-1);KitSet(engine,"_lastConsumed",-1);KitSet(engine,"_admissionToken",-1);KitSet(engine,"_lastDecodedToken",-1);KitSet(engine,"_compactWords",4+packedWords);KitSet(engine,"_dirtyMaskWords",(packedWords+31)/32);KitSet(engine,"_words",4+packedWords+1+(packedWords+31)/32);
    var entries=(System.Collections.IList)KitGet(engine,"_entries");
    foreach(int index in indices)
    {
        while(entries.Count<index){var padding=KitNew(engine,"Entry");KitSet(padding,"retired",true);entries.Add(padding);}
        KitAddCandidate(engine,Cube("HiZ engine index"+index).GetComponent<MeshRenderer>());
    }
    return engine;
}
// One whole packet in the production layout: header, packed lanes, predecessor token and GPU dirty-word mask.
object Packet(object engine,byte raw=1,int visibleIndex=-1,int age=0)
{
    var slot=KitNew(engine,"Slot");var data=new uint[(int)KitGet(engine,"_words")];for(int w=4;w<4+packedWords;w++)data[w]=0x03030303u;
    foreach(int i in indices){int local=4+i/4;data[local]=(data[local]&~255u)|(i==visibleIndex?0u:raw);}
    KitSet(slot,"token",++token);KitSet(slot,"generation",(int)KitGet(engine,"_generation"));KitSet(slot,"frame",Time.frameCount-age);KitSet(slot,"sourceBoxCount",385);KitSet(slot,"data",data);KitSet(slot,"position",camera.transform.position);KitSet(slot,"rotation",camera.transform.rotation);KitSet(slot,"projection",camera.projectionMatrix);KitSet(slot,"queryProjection",camera.projectionMatrix);KitCall(engine,"SnapshotCoverage",slot);return slot;
}
void Consume(object engine,object slot,string reason=null)
{
    KitSet(engine,"_retained",slot);KitSet(engine,"_budgetFrame",-1);if(reason==null)reason=(string)KitCall(engine,"Stale",slot,camera);KitCall(engine,"ConsumeRetained",reason);
}
// Every registered renderer lane gets raw, except the lanes of the registry's 128-lane group onlyGroup, which get raw 1 (occluded).
object WavePacket(object engine,byte raw,int onlyGroup=-1)
{
    var slot=Packet(engine);var members=(System.Collections.IList)KitGet(engine,"_entries");KitSet(slot,"sourceBoxCount",members.Count);var data=(uint[])KitGet(slot,"data");
    for(int index=0;index<members.Count;index++)if(KitGet(members[index],"renderer")!=null)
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
            before=(long)KitGet(engine,"_confirmationClock");
            var slot=Packet(engine);Consume(engine,slot);
            Check((long)KitGet(engine,"_confirmationClock")==before+1,"every query advances confirmation exactly once");
            long clock=(long)KitGet(engine,"_confirmationClock");Consume(engine,slot);Check((long)KitGet(engine,"_confirmationClock")==clock,"a retained packet never adds evidence");
        }
        Check(indices.All(i=>KitRenderer(engine,i).forceRenderingOff),"two full sources hide actual native renderers");
        var reveal=Packet(engine,1,0);KitSet(KitSettingsOf(engine),"HideBudget._typedValue",0);Consume(engine,reveal);
        Check(!KitRenderer(engine,0).forceRenderingOff&&indices.Skip(1).All(i=>KitRenderer(engine,i).forceRenderingOff),"local visible lane reveals immediately without hide budget");KitSet(KitSettingsOf(engine),"HideBudget._typedValue",256);
        // Real Stale age gate: the source frame, not the dispatch frame, enforces the effective age limit.
        const int ageLimit=6; // MaxAge configured in Engine()
        before=(long)KitGet(engine,"_confirmationClock");Consume(engine,Packet(engine,1,-1,ageLimit+1));
        Check((long)KitGet(engine,"_confirmationClock")==before&&!(bool)KitGet(engine,"_validConfirmationSample"),"source frame, not dispatch frame, enforces the MaxAge limit "+ageLimit);
        // Geometry revocation recorded on a captured packet guards that lane with uncertainty and restores native ownership.
        int moved=indices[3];var old=Packet(engine);KitCall(engine,"InvalidateEntry",moved);((HashSet<int>)KitGet(old,"invalidatedEntries")).Add(moved);Consume(engine,old);
        Check(!KitRenderer(engine,moved).forceRenderingOff&&(((uint[])KitGet(old,"data"))[4+moved/4]&255u)==90u,"local guard rewrites only the matching lane and restores native ownership");
        // A renderer registered after the capture cannot borrow the packet's reserved lanes as occlusion proof.
        var members=(System.Collections.IList)KitGet(engine,"_entries");while(members.Count<512){var padding=KitNew(engine,"Entry");KitSet(padding,"retired",true);members.Add(padding);}
        var pending=Packet(engine);var slots=(Array)KitGet(engine,"_slots");slots.SetValue(pending,0);
        var lateObject=Cube("HiZ engine late membership");var lateRenderer=lateObject.GetComponent<MeshRenderer>();KitAddCandidate(engine,lateRenderer);
        Check(((HashSet<int>)KitGet(pending,"invalidatedEntries")).Contains(512),"late registry membership revokes the captured packet");
        var lateData=(uint[])KitGet(pending,"data");lateData[4+128]=(lateData[4+128]&~255u)|1u;Consume(engine,pending);
        Check(!lateRenderer.forceRenderingOff&&(lateData[4+128]&255u)==90u,"post-capture entry cannot borrow reserved GPU lanes as valid occlusion proof");
        Array.Clear(slots,0,slots.Length);
        // New source membership beneath an inactive player invalidates held geometry natively.
        var player=new GameObject("HiZ engine inactive player");objects.Add(player);player.SetActive(false);player.AddComponent<EFT.Player>();KitRenderer(engine,128).transform.SetParent(player.transform,true);KitCall(engine,"RejectPlayerAncestry",128);
        Check(!KitRenderer(engine,128).forceRenderingOff,"player reparent restores actual renderer flags");
        var frozenCandidate=Packet(engine);Consume(engine,frozenCandidate);long writes=KitStat(engine,"StateWrites");string frozen=(string)KitCall(engine,"ToggleFreeze");Check((bool)KitGet(engine,"Frozen")&&KitStat(engine,"StateWrites")==writes,"freeze preserves actual applied state");KitCall(engine,"ToggleFreeze");Check(!(bool)KitGet(engine,"Frozen"),"resume discards the old generation");
        KitRestoreAll(engine);
    }
    {
        var engine=Engine();var cfg=KitSettingsOf(engine);KitSet(cfg,"StableQueries._typedValue",1);KitSet(cfg,"HideBudget._typedValue",0);
        for(int n=0;n<64;n++)KitAddCandidate(engine,Cube("HiZ engine mature wave item"+n).GetComponent<MeshRenderer>());
        Consume(engine,WavePacket(engine,1));
        const int population=68;Check(((List<int>)KitGet(engine,"_waiting")).Count==population&&KitOwnedCount(engine)==0,"large source maturity waits while configured budget is zero");
        KitSet(cfg,"HideBudget._typedValue",16);const int cap=16;
        Check((int)KitGet(engine,"EffectiveHideBudget")==cap,"effective nonurgent cap is the configured hide budget");
        for(int frame=0;frame<80&&KitOwnedCount(engine)<population;frame++)
        {
            KitSet(engine,"_budgetFrame",-1);long before=KitStat(engine,"HideTransitions");KitCall(engine,"PumpSuppression",false);
            Check(KitStat(engine,"HideTransitions")-before<=cap&&(int)KitGet(engine,"_confirmationAdmissions")<=cap&&(int)KitGet(engine,"_hideAttempts")<=cap,"mature admission and actual native hide attempts share the per-frame cap");
            long writes=KitStat(engine,"StateWrites");KitCall(engine,"PumpSuppression",false);Check(KitStat(engine,"StateWrites")==writes,"second pump in the same simulated frame cannot double the cap");
        }
        Check(KitOwnedCount(engine)==population,"budgeted native maturity drains fully on subsequent simulated frames");
        KitRestoreAll(engine);KitSet(engine,"_budgetFrame",-1);long hides=KitStat(engine,"HideTransitions");KitCall(engine,"PumpSuppression",false);
        Check(KitStat(engine,"HideTransitions")-hides==cap&&KitPendingCount(engine)==population-cap,"already-admitted desired reapplication is separately bounded at the hide-attempt cap");
        for(int frame=0;frame<80&&KitOwnedCount(engine)<population;frame++){KitSet(engine,"_budgetFrame",-1);KitCall(engine,"PumpSuppression",false);}
        Check(KitOwnedCount(engine)==population,"budgeted desired reapplication drains without a fresh packet");
        // Reveal ONLY global group3: index384 plus appended385..448 (65); keep group0/1 occluded.
        KitSet(cfg,"HideBudget._typedValue",0);long restores=KitStat(engine,"RestoreTransitions");Consume(engine,WavePacket(engine,0,3));
        Check(KitStat(engine,"RestoreTransitions")-restores==65&&KitStat(engine,"LastNewRestores")==65&&indices.Take(3).All(i=>KitRenderer(engine,i).forceRenderingOff),"crowded visible group restores all 65 native renderers immediately despite zero nonurgent budget");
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
