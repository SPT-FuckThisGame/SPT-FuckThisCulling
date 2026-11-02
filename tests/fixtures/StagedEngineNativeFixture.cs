// Run through Invoke-Bridge.ps1 after building the candidate DLL. CPU/native flags only:
// no camera render, scene stepping, GPU dispatch, readback or timing/performance claim.
bool wasPaused=EditorApplication.isPaused;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=assembly.GetType("FuckThisCulling.Plugin",true);var st=et.GetNestedType("Slot",BindingFlags.NonPublic);var bt=et.GetNestedType("Box",BindingFlags.NonPublic);var entryType=et.GetNestedType("Entry",BindingFlags.NonPublic);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
object Call(object o,string n,params object[] args)=>o.GetType().GetMethod(n,flags).Invoke(o,args);
var cfg=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(cfg.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
int checks=0,token=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Engine native: "+why);}
var objects=new List<GameObject>();var engines=new List<object>();
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
var cameraObject=new GameObject("HiZ engine CPU camera");objects.Add(cameraObject);var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;
const int capacity=520,packedWords=130;
int[] indices={0,128,256,384};
object Engine()
{
    var host=Empty(ht);Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode"),"D"));Set(host,"_debugSetting",Config(false));
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(host,n,Config(true));
    Set(host,"KeepShadows",Config(false));Set(host,"CoverJitterCycle",Config(false));Set(host,"StableQueries",Config(2));Set(host,"BoundsScale",Config(1.05f));Set(host,"BoundsPadding",Config(.75f));Set(host,"HideBudget",Config(256));Set(host,"MaxExternalStatusChecksPerFrame",Config(32));Set(host,"MaxAge",Config(6));Set(host,"MotionDistance",Config(1f));Set(host,"MotionAngle",Config(10f));Set(host,"DepthBias",Config(.001f));
    var engine=Empty(et);engines.Add(engine);Set(engine,"_host",host);Set(engine,"_camera",camera);Set(engine,"_pc",Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate"),true));Set(engine,"_mask",camera.cullingMask);Set(engine,"_width",camera.pixelWidth);Set(engine,"_height",camera.pixelHeight);Set(engine,"_registryReady",true);Set(engine,"_generation",1);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);Set(engine,"_confirmationHead",-1);Set(engine,"_confirmationTail",-1);Set(engine,"_budgetFrame",-1);Set(engine,"_coverageFrame",-1);Set(engine,"_lastConsumed",-1);Set(engine,"_admissionToken",-1);Set(engine,"_lastDecodedToken",-1);Set(engine,"_compactWords",4+packedWords);Set(engine,"_dirtyMaskWords",(packedWords+31)/32);Set(engine,"_words",4+packedWords+1+(packedWords+31)/32);
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"_boxes",Array.CreateInstance(bt,capacity));Set(engine,"_applyQueue",new int[capacity]);Set(engine,"_slots",Array.CreateInstance(st,3));Set(engine,"_deltaCache",Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));
    var entries=(System.Collections.IList)Get(engine,"_entries");
    foreach(int index in indices)
    {
        while(entries.Count<index){var padding=Activator.CreateInstance(entryType,true);Set(padding,"retired",true);entries.Add(padding);}
        var go=Cube("HiZ engine index"+index);var r=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);
    }
    return engine;
}
// One whole packet in the production layout: header, packed lanes, predecessor token and GPU dirty-word mask.
object Packet(object engine,byte raw=1,int visibleIndex=-1,int age=0)
{
    var slot=Activator.CreateInstance(st,true);var data=new uint[(int)Get(engine,"_words")];for(int w=4;w<4+packedWords;w++)data[w]=0x03030303u;
    foreach(int i in indices){int local=4+i/4;data[local]=(data[local]&~255u)|(i==visibleIndex?0u:raw);}
    Set(slot,"token",++token);Set(slot,"generation",(int)Get(engine,"_generation"));Set(slot,"frame",Time.frameCount-age);Set(slot,"sourceBoxCount",385);Set(slot,"data",data);Set(slot,"position",camera.transform.position);Set(slot,"rotation",camera.transform.rotation);Set(slot,"projection",camera.projectionMatrix);Set(slot,"queryProjection",camera.projectionMatrix);Call(engine,"SnapshotCoverage",slot);return slot;
}
void Consume(object engine,object slot,string reason=null)
{
    Set(engine,"_retained",slot);Set(engine,"_budgetFrame",-1);if(reason==null)reason=(string)Call(engine,"Stale",slot,camera);Call(engine,"ConsumeRetained",reason);
}
MeshRenderer Renderer(object engine,int index)=> (MeshRenderer)Get(((System.Collections.IList)Get(engine,"_entries"))[index],"renderer");
// Every registered renderer lane gets raw, except the lanes of the registry's 128-lane group onlyGroup, which get raw 1 (occluded).
object WavePacket(object engine,byte raw,int onlyGroup=-1)
{
    var slot=Packet(engine);var members=(System.Collections.IList)Get(engine,"_entries");Set(slot,"sourceBoxCount",members.Count);var data=(uint[])Get(slot,"data");
    for(int index=0;index<members.Count;index++)if(Get(members[index],"renderer")!=null)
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
            before=(long)Get(engine,"_confirmationClock");
            var slot=Packet(engine);Consume(engine,slot);
            Check((long)Get(engine,"_confirmationClock")==before+1,"every query advances confirmation exactly once");
            long clock=(long)Get(engine,"_confirmationClock");Consume(engine,slot);Check((long)Get(engine,"_confirmationClock")==clock,"a retained packet never adds evidence");
        }
        Check(indices.All(i=>Renderer(engine,i).forceRenderingOff),"two full sources hide actual native renderers");
        var reveal=Packet(engine,1,0);Set(Get(engine,"_host"),"HideBudget",Config(0));Consume(engine,reveal);
        Check(!Renderer(engine,0).forceRenderingOff&&indices.Skip(1).All(i=>Renderer(engine,i).forceRenderingOff),"local visible lane reveals immediately without hide budget");Set(Get(engine,"_host"),"HideBudget",Config(256));
        // Real Stale age gate: the source frame, not the dispatch frame, enforces the effective age limit.
        const int ageLimit=6; // MaxAge configured in Engine()
        before=(long)Get(engine,"_confirmationClock");Consume(engine,Packet(engine,1,-1,ageLimit+1));
        Check((long)Get(engine,"_confirmationClock")==before&&!(bool)Get(engine,"_validConfirmationSample"),"source frame, not dispatch frame, enforces the MaxAge limit "+ageLimit);
        // Geometry revocation recorded on a captured packet guards that lane with uncertainty and restores native ownership.
        int moved=indices[3];var old=Packet(engine);Call(engine,"InvalidateEntry",moved);((HashSet<int>)Get(old,"invalidatedEntries")).Add(moved);Consume(engine,old);
        Check(!Renderer(engine,moved).forceRenderingOff&&(((uint[])Get(old,"data"))[4+moved/4]&255u)==90u,"local guard rewrites only the matching lane and restores native ownership");
        // A renderer registered after the capture cannot borrow the packet's reserved lanes as occlusion proof.
        var members=(System.Collections.IList)Get(engine,"_entries");while(members.Count<512){var padding=Activator.CreateInstance(entryType,true);Set(padding,"retired",true);members.Add(padding);}
        var pending=Packet(engine);var slots=(Array)Get(engine,"_slots");slots.SetValue(pending,0);
        var lateObject=Cube("HiZ engine late membership");var lateRenderer=lateObject.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",lateRenderer,lateObject.GetComponent<MeshFilter>(),lateRenderer.sharedMaterials);
        Check(((HashSet<int>)Get(pending,"invalidatedEntries")).Contains(512),"late registry membership revokes the captured packet");
        var lateData=(uint[])Get(pending,"data");lateData[4+128]=(lateData[4+128]&~255u)|1u;Consume(engine,pending);
        Check(!lateRenderer.forceRenderingOff&&(lateData[4+128]&255u)==90u,"post-capture entry cannot borrow reserved GPU lanes as valid occlusion proof");
        Array.Clear(slots,0,slots.Length);
        // New source membership beneath an inactive player invalidates held geometry natively.
        var player=new GameObject("HiZ engine inactive player");objects.Add(player);player.SetActive(false);player.AddComponent<EFT.Player>();Renderer(engine,128).transform.SetParent(player.transform,true);Call(engine,"RejectPlayerAncestry",128);
        Check(!Renderer(engine,128).forceRenderingOff,"player reparent restores actual renderer flags");
        var frozenCandidate=Packet(engine);Consume(engine,frozenCandidate);long writes=(long)Get(engine,"StateWrites");string frozen=(string)Call(engine,"ToggleFreeze");Check((bool)et.GetProperty("Frozen",flags).GetValue(engine,null)&&(long)Get(engine,"StateWrites")==writes,"freeze preserves actual applied state");Call(engine,"ToggleFreeze");Check(!(bool)et.GetProperty("Frozen",flags).GetValue(engine,null),"resume discards the old generation");
        Call(engine,"RestoreAll");
    }
    {
        var engine=Engine();var host=Get(engine,"_host");Set(host,"StableQueries",Config(1));Set(host,"HideBudget",Config(0));
        for(int n=0;n<64;n++){var go=Cube("HiZ engine mature wave item"+n);var r=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);}
        Consume(engine,WavePacket(engine,1));
        const int population=68;Check(((List<int>)Get(engine,"_waiting")).Count==population&&((List<int>)Get(engine,"_owned")).Count==0,"large source maturity waits while configured budget is zero");
        Set(host,"HideBudget",Config(16));const int cap=16;
        Check((int)et.GetProperty("EffectiveHideBudget",flags).GetValue(engine,null)==cap,"effective nonurgent cap is the configured hide budget");
        for(int frame=0;frame<80&&((List<int>)Get(engine,"_owned")).Count<population;frame++)
        {
            Set(engine,"_budgetFrame",-1);long before=(long)Get(engine,"HideTransitions");Call(engine,"PumpSuppression",false);
            Check((long)Get(engine,"HideTransitions")-before<=cap&&(int)Get(engine,"_confirmationAdmissions")<=cap&&(int)Get(engine,"_hideAttempts")<=cap,"mature admission and actual native hide attempts share the per-frame cap");
            long writes=(long)Get(engine,"StateWrites");Call(engine,"PumpSuppression",false);Check((long)Get(engine,"StateWrites")==writes,"second pump in the same simulated frame cannot double the cap");
        }
        Check(((List<int>)Get(engine,"_owned")).Count==population,"budgeted native maturity drains fully on subsequent simulated frames");
        Call(engine,"RestoreAll");Set(engine,"_budgetFrame",-1);long hides=(long)Get(engine,"HideTransitions");Call(engine,"PumpSuppression",false);
        Check((long)Get(engine,"HideTransitions")-hides==cap&&(int)Get(engine,"_pendingCount")==population-cap,"already-admitted desired reapplication is separately bounded at the hide-attempt cap");
        for(int frame=0;frame<80&&((List<int>)Get(engine,"_owned")).Count<population;frame++){Set(engine,"_budgetFrame",-1);Call(engine,"PumpSuppression",false);}
        Check(((List<int>)Get(engine,"_owned")).Count==population,"budgeted desired reapplication drains without a fresh packet");
        // Reveal ONLY global group3: index384 plus appended385..448 (65); keep group0/1 occluded.
        Set(host,"HideBudget",Config(0));long restores=(long)Get(engine,"RestoreTransitions");Consume(engine,WavePacket(engine,0,3));
        Check((long)Get(engine,"RestoreTransitions")-restores==65&&(int)Get(engine,"LastNewRestores")==65&&indices.Take(3).All(i=>Renderer(engine,i).forceRenderingOff),"crowded visible group restores all 65 native renderers immediately despite zero nonurgent budget");
        Call(engine,"RestoreAll");
    }
    var result="STAGED_ENGINE_NATIVE_PASS checks="+checks+"; actual ConsumeRetained over whole packets with the production mask layout, classification/native flags, once-per-query proof, retained pumping, age fail-open, captured-packet revocation and late membership, reparent, freeze/generation; mature-wave admission/hide-attempt caps, same-frame budget sharing, draining and 65-renderer urgent reveal without a nonurgent cap. CPU/native only; no GPU or performance acceptance.";
    string evidence="@@OUT@@/staged-engine-native-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")+"-"+Guid.NewGuid().ToString("N")+".txt";
    System.IO.File.WriteAllText(evidence,result);return result+";artifact="+evidence;
}
finally
{
    try{foreach(var engine in engines)Call(engine,"RestoreAll");}
    finally
    {
        try{foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);}
        finally{EditorApplication.isPaused=wasPaused;}
    }
}
