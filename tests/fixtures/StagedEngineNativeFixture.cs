// Run through Invoke-Bridge.ps1 after building the candidate DLL. CPU/native flags only:
// no camera render, scene stepping, GPU dispatch, readback or timing/performance claim.
bool wasPaused=EditorApplication.isPaused;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var et=assembly.GetType("FuckThisCulling.VisibilityEngine",true);var ht=assembly.GetType("FuckThisCulling.Plugin",true);var st=et.GetNestedType("Slot",BindingFlags.NonPublic);var bt=et.GetNestedType("Box",BindingFlags.NonPublic);var entryType=et.GetNestedType("Entry",BindingFlags.NonPublic);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
object Call(object o,string n,params object[] args)=>o.GetType().GetMethod(n,flags).Invoke(o,args);
var cfg=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(cfg.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
int checks=0,token=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Staged engine native: "+why);}
var objects=new List<GameObject>();var engines=new List<object>();
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
var cameraObject=new GameObject("HiZ staged CPU camera");objects.Add(cameraObject);var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;
const int capacity=520,packedWords=130;
int[] indices={0,128,256,384};
object Engine(int interval)
{
    var host=Empty(ht);Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode"),"D"));Set(host,"debugSetting",Config(false));
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(host,n,Config(true));
    Set(host,"KeepShadows",Config(false));Set(host,"CoverJitterCycle",Config(false));Set(host,"StableQueries",Config(2));Set(host,"BoundsScale",Config(1.05f));Set(host,"BoundsPadding",Config(.75f));Set(host,"HideBudget",Config(256));Set(host,"DisabledCheckBudget",Config(32));Set(host,"MaxAge",Config(6));Set(host,"MotionDistance",Config(1f));Set(host,"MotionAngle",Config(10f));Set(host,"DepthBias",Config(.001f));
    var engine=Empty(et);engines.Add(engine);Set(engine,"host",host);Set(engine,"camera",camera);Set(engine,"pc",Activator.CreateInstance(assembly.GetType("FuckThisCulling.PcGeometryGate"),true));Set(engine,"mask",camera.cullingMask);Set(engine,"width",camera.pixelWidth);Set(engine,"height",camera.pixelHeight);Set(engine,"registryReady",true);Set(engine,"generation",1);Set(engine,"pendingHead",-1);Set(engine,"pendingTail",-1);Set(engine,"confirmationHead",-1);Set(engine,"confirmationTail",-1);Set(engine,"budgetFrame",-1);Set(engine,"coverageFrame",-1);Set(engine,"lastConsumed",-1);Set(engine,"admissionToken",-1);Set(engine,"lastDecodedToken",-1);Set(engine,"consumedCycle",-1);Set(engine,"compactWords",4+packedWords);Set(engine,"words",4+packedWords);Set(engine,"queryInterval",interval);Set(engine,"stagedPath",interval>1);Set(engine,"snapshot",Activator.CreateInstance(st,true));
    foreach(string n in new[]{"entries","owned","desired","retry","waiting","levels","rendererIndex","ownerEntries","scanSeen","dynamicEntries","dirtyBounds","freeDynamicEntries","ownerQueue","queuedOwners","retiredOwners","activationDeadline"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"boxes",Array.CreateInstance(bt,capacity));Set(engine,"applyQueue",new int[capacity]);Set(engine,"slots",Array.CreateInstance(st,3));Set(engine,"deltaCache",Activator.CreateInstance(assembly.GetType("FuckThisCulling.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));
    var entries=(System.Collections.IList)Get(engine,"entries");
    foreach(int index in indices)
    {
        while(entries.Count<index){var padding=Activator.CreateInstance(entryType,true);Set(padding,"retired",true);entries.Add(padding);}
        var go=Cube("HiZ staged N"+interval+" index"+index);var r=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);
    }
    return engine;
}
int Slices(int interval)=>Math.Min(interval,5);
void Range(int interval,int slice,out int first,out int count)
{
    var args=new object[]{packedWords,interval,slice,0,0,0};et.GetMethod("SnapshotRange",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,args);first=(int)args[3];count=(int)args[4];
}
object Packet(object engine,int interval,int cycle,int slice,byte raw=1,int visibleIndex=-1,int age=0)
{
    Range(interval,slice,out int first,out int count);var slot=Activator.CreateInstance(st,true);var data=new uint[4+count];for(int w=4;w<data.Length;w++)data[w]=0x03030303u;
    foreach(int i in indices)if(i/128%Slices(interval)==slice){int local=4+(i/128/Slices(interval))*32+(i/4&31);data[local]=(data[local]&~255u)|(i==visibleIndex?0u:raw);}
    Set(slot,"groupStride",Slices(interval));
    Set(slot,"token",++token);Set(slot,"generation",(int)Get(engine,"generation"));Set(slot,"frame",Time.frameCount-age);Set(slot,"sourceCycleToken",cycle);Set(slot,"sliceIndex",slice);Set(slot,"sliceCount",Slices(interval));Set(slot,"firstWord",first);Set(slot,"wordCount",count);Set(slot,"sourceBoxCount",385);Set(slot,"ranged",interval>1);Set(slot,"data",data);Set(slot,"position",camera.transform.position);Set(slot,"rotation",camera.transform.rotation);Set(slot,"projection",camera.projectionMatrix);Set(slot,"queryProjection",camera.projectionMatrix);Set(slot,"jitterPhase",cycle%4);Set(slot,"jitterPhases",4);Call(engine,"SnapshotCoverage",slot);return slot;
}
void Consume(object engine,object slot,string reason=null)
{
    Set(engine,"retained",slot);Set(engine,"budgetFrame",-1);if(reason==null)reason=(string)Call(engine,"Stale",slot,camera);Call(engine,"ConsumeRetained",reason);
}
MeshRenderer Renderer(object engine,int index)=> (MeshRenderer)Get(((System.Collections.IList)Get(engine,"entries"))[index],"renderer");
object WavePacket(object engine,int interval,int cycle,int slice,byte raw,int onlyGroup=-1)
{
    var slot=Packet(engine,interval,cycle,slice);var members=(System.Collections.IList)Get(engine,"entries");Set(slot,"sourceBoxCount",members.Count);var data=(uint[])Get(slot,"data");
    for(int index=0;index<members.Count;index++)if(Get(members[index],"renderer")!=null)
    {
        int local=(int)et.GetMethod("PacketLocalWord",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{slot,index/4});if(local<0)continue;
        byte laneRaw=onlyGroup<0||index/128==onlyGroup?raw:(byte)1;
        int shift=(index&3)*8;data[4+local]=(data[4+local]&~(255u<<shift))|((uint)laneRaw<<shift);
    }
    return slot;
}
try
{
    EditorApplication.isPaused=true;
    foreach(int interval in new[]{1,2,3,4})
    {
        var engine=Engine(interval);long before=0;
        var seen=new bool[packedWords];int sum=0;
        for(int slice=0;slice<Slices(interval);slice++){Range(interval,slice,out int first,out int count);for(int local=0;local<count;local++){int global=first+local/32*32*Slices(interval)+(local&31);Check(global<packedWords&&!seen[global],"interleaved groups are disjoint and capacity bounded");seen[global]=true;sum++;}}
        Check(sum==packedWords&&seen.All(x=>x),"N"+interval+" covers every packed word including tail");
        for(int cycle=1;cycle<=2;cycle++)
        {
            before=(long)Get(engine,"confirmationClock");
            for(int slice=0;slice<Slices(interval);slice++)
            {
                var slot=Packet(engine,interval,cycle*100,slice);Consume(engine,slot);
                Check((long)Get(engine,"confirmationClock")==before+(slice==Slices(interval)-1?1:0),"N"+interval+" advances exactly once per source");
                long clock=(long)Get(engine,"confirmationClock");Consume(engine,slot);Check((long)Get(engine,"confirmationClock")==clock,"retained slice never adds evidence");
            }
        }
        Check(indices.All(i=>Renderer(engine,i).forceRenderingOff),"N"+interval+" two full sources hide actual native renderers");
        var reveal=Packet(engine,interval,300,0,1,0);Set(Get(engine,"host"),"HideBudget",Config(0));Consume(engine,reveal);
        Check(!Renderer(engine,0).forceRenderingOff&&indices.Skip(1).All(i=>Renderer(engine,i).forceRenderingOff),"N"+interval+" local visible lane reveals immediately without hide budget or outside-range zeroes");Set(Get(engine,"host"),"HideBudget",Config(256));
        if(interval>1)
        {
            before=(long)Get(engine,"confirmationClock");
            for(int slice=1;slice<Slices(interval);slice++)Consume(engine,Packet(engine,interval,300,slice),slice==1?"rotation/cut":"");
            Check((long)Get(engine,"confirmationClock")==before,"one invalid slice poisons the logical source");
            // Real Stale age gate: staged cadence allows MaxAge+interval-1 (8 at interval 3); one frame past it must reject.
            int ageLimit=(int)engine.GetType().GetProperty("EffectiveMaxAge",flags).GetValue(engine);Check(ageLimit==6+interval-1,"effective age limit scales with interval "+interval+": "+ageLimit);
            before=(long)Get(engine,"confirmationClock");for(int slice=0;slice<Slices(interval);slice++)Consume(engine,Packet(engine,interval,400,slice,1,-1,ageLimit+1));
            Check((long)Get(engine,"confirmationClock")==before&&!(bool)Get(engine,"validConfirmationSample"),"source frame, not dispatch frame, enforces the effective age limit "+ageLimit);
            var snapshot=Get(engine,"snapshot");Call(engine,"CaptureSource",snapshot);Set(snapshot,"sourceCycleToken",500);Set(engine,"snapshotActive",true);Set(engine,"snapshotSlices",Slices(interval));Set(engine,"nextSlice",Slices(interval)-1);
            int moved=indices[Slices(interval)-1];Call(engine,"InvalidateEntry",moved);Check(((HashSet<int>)Get(snapshot,"invalidatedEntries")).Contains(moved),"future unsent slice receives geometry revocation");
            var members=(System.Collections.IList)Get(engine,"entries");while(members.Count<512){var padding=Activator.CreateInstance(entryType,true);Set(padding,"retired",true);members.Add(padding);}
            var lateObject=Cube("HiZ staged late source membership N"+interval);var lateRenderer=lateObject.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",lateRenderer,lateObject.GetComponent<MeshFilter>(),lateRenderer.sharedMaterials);
            Check(((HashSet<int>)Get(snapshot,"invalidatedEntries")).Contains(512),"late registry membership also revokes the still-active source snapshot");
            var unsent=Activator.CreateInstance(st,true);Set(engine,"camera",null);Call(engine,"PrepareQuerySlot",unsent);Set(engine,"camera",camera);
            Check((int)Get(unsent,"sourceCycleToken")==500&&(int)Get(unsent,"frame")== (int)Get(snapshot,"frame")&&((HashSet<int>)Get(unsent,"invalidatedEntries")).Contains(moved),"unsent range copies source metadata and revocations without a live camera");
            var old=Packet(engine,interval,500,Slices(interval)-1);((HashSet<int>)Get(old,"invalidatedEntries")).Add(moved);Consume(engine,old);
            int guardedLocal=(int)et.GetMethod("PacketLocalWord",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{old,moved/4});
            Check(!Renderer(engine,moved).forceRenderingOff&&(((uint[])Get(old,"data"))[4+guardedLocal]&255u)==90u,"local guard rewrites only matching lane and restores native ownership");
            Set(engine,"snapshotActive",false);
            var earlier=Packet(engine,interval,550,0);var later=Packet(engine,interval,550,1);var slots=(Array)Get(engine,"slots");slots.SetValue(earlier,0);slots.SetValue(later,1);slots.SetValue(old,2);
            Set(earlier,"busy",true);Set(later,"ready",true);Set(engine,"lastRangeConsumeFrame",-1);
            Check(!(bool)Call(engine,"SelectRangePacket")&&ReferenceEquals(Get(engine,"retained"),old),"busy earliest token cannot be overtaken by another ready slice");
            Set(earlier,"busy",false);Set(earlier,"ready",true);Check((bool)Call(engine,"SelectRangePacket")&&ReferenceEquals(Get(engine,"retained"),earlier),"earliest ready range is selected, not newest");
            Consume(engine,earlier);Check(!(bool)Call(engine,"SelectRangePacket")&&(bool)Get(later,"ready"),"only one ready range is consumed in a simulated gameplay frame");
            Set(engine,"lastRangeConsumeFrame",-1);Check((bool)Call(engine,"SelectRangePacket")&&ReferenceEquals(Get(engine,"retained"),later),"next simulated frame retains the different pending slice");Consume(engine,later);
            for(int slice=2;slice<Slices(interval);slice++)Consume(engine,Packet(engine,interval,550,slice));
            Array.Clear(slots,0,slots.Length);
            before=(long)Get(engine,"confirmationClock");Consume(engine,Packet(engine,interval,560,0));Consume(engine,Packet(engine,interval,560,0));
            for(int slice=1;slice<Slices(interval);slice++)Consume(engine,Packet(engine,interval,560,slice));
            Check((long)Get(engine,"confirmationClock")==before,"a duplicate slice with a different dispatch token poisons the source rather than advancing evidence");
            for(int slice=0;slice<Slices(interval);slice++)Consume(engine,Packet(engine,interval,540,slice));
            Check((long)Get(engine,"confirmationClock")==before,"an old logical source cannot add proof even with fresh dispatch tokens");
            var latePacket=Packet(engine,interval,570,4%Slices(interval));int lateLocal=(int)et.GetMethod("PacketLocalWord",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{latePacket,128});var lateData=(uint[])Get(latePacket,"data");lateData[4+lateLocal]=(lateData[4+lateLocal]&~255u)|1u;Consume(engine,latePacket);
            Check(!lateRenderer.forceRenderingOff&&(lateData[4+lateLocal]&255u)==90u,"post-snapshot entry cannot borrow reserved GPU lanes as valid occlusion proof");
        }
        // New source membership beneath an inactive player invalidates held geometry natively.
        var player=new GameObject("HiZ staged inactive player");objects.Add(player);player.SetActive(false);player.AddComponent<EFT.Player>();Renderer(engine,128).transform.SetParent(player.transform,true);Call(engine,"RejectPlayerAncestry",128);
        Check(!Renderer(engine,128).forceRenderingOff,"N"+interval+" player reparent restores actual renderer flags");
        var frozenCandidate=Packet(engine,interval,600,0);Consume(engine,frozenCandidate);long writes=(long)Get(engine,"StateWrites");string frozen=(string)Call(engine,"ToggleFreeze");Check((bool)et.GetProperty("Frozen",flags).GetValue(engine,null)&&(long)Get(engine,"StateWrites")==writes,"freeze preserves actual applied state");Call(engine,"ToggleFreeze");Check(!(bool)et.GetProperty("Frozen",flags).GetValue(engine,null),"resume discards old generation without applying future slices");
        int generation=(int)Get(engine,"generation");var cadenceType=assembly.GetType("FuckThisCulling.QueryCadence");var cadence=Empty(cfg.MakeGenericType(cadenceType));Set(cadence,"_typedValue",Enum.ToObject(cadenceType,interval==1?4:1));Set(Get(engine,"host"),"Cadence",cadence);writes=(long)Get(engine,"StateWrites");Call(engine,"SyncQueryCadence");
        Check((int)Get(engine,"generation")>generation&&(long)Get(engine,"StateWrites")==writes&&Get(engine,"retained")==null,"cadence cutover discards old packets/proof and preserves native geometry");
        Call(engine,"RestoreAll");
    }
    foreach(int interval in new[]{2,3,4})
    {
        var engine=Engine(interval);var host=Get(engine,"host");Set(host,"StableQueries",Config(1));Set(host,"HideBudget",Config(0));
        for(int n=0;n<64;n++){var go=Cube("HiZ staged mature wave N"+interval+" item"+n);var r=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);}
        for(int slice=0;slice<Slices(interval);slice++)Consume(engine,WavePacket(engine,interval,10000,slice,1));
        const int population=68;Check(((List<int>)Get(engine,"waiting")).Count==population&&((List<int>)Get(engine,"owned")).Count==0,"large logical-source maturity waits while configured budget is zero");
        Set(host,"HideBudget",Config(16));int cap=(16+Slices(interval)-1)/Slices(interval);
        Check((int)et.GetProperty("StagedHideBudget",flags).GetValue(engine,null)==cap,"effective nonurgent cap is ceil(configured budget / slice count)");
        for(int frame=0;frame<80&&((List<int>)Get(engine,"owned")).Count<population;frame++)
        {
            Set(engine,"budgetFrame",-1);long before=(long)Get(engine,"HideTransitions");Call(engine,"PumpSuppression",false);
            Check((long)Get(engine,"HideTransitions")-before<=cap&&(int)Get(engine,"confirmationAdmissions")<=cap&&(int)Get(engine,"hideAttempts")<=cap,"mature admission and actual native hide attempts share the staged per-frame cap N"+interval);
            long writes=(long)Get(engine,"StateWrites");Call(engine,"PumpSuppression",false);Check((long)Get(engine,"StateWrites")==writes,"second pump in the same simulated frame cannot double the cap");
        }
        Check(((List<int>)Get(engine,"owned")).Count==population,"budgeted native maturity drains fully on subsequent simulated gap frames");
        Call(engine,"RestoreAll");Set(engine,"budgetFrame",-1);long hides=(long)Get(engine,"HideTransitions");Call(engine,"PumpSuppression",false);
        Check((long)Get(engine,"HideTransitions")-hides==cap&&(int)Get(engine,"pendingCount")==population-cap,"already-admitted desired reapplication is separately bounded at the hide-attempt cap");
        for(int frame=0;frame<80&&((List<int>)Get(engine,"owned")).Count<population;frame++){Set(engine,"budgetFrame",-1);Call(engine,"PumpSuppression",false);}
        Check(((List<int>)Get(engine,"owned")).Count==population,"budgeted desired reapplication drains without a fresh packet");
        // A cohort can own several interleaved groups. Reveal ONLY global group3:
        // index384 plus appended385..448 (65); keep co-owned group0/1 occluded.
        Set(host,"HideBudget",Config(0));long restores=(long)Get(engine,"RestoreTransitions");Consume(engine,WavePacket(engine,interval,11000,3%Slices(interval),0,3));
        Check((long)Get(engine,"RestoreTransitions")-restores==65&&(int)Get(engine,"LastNewRestores")==65&&indices.Take(3).All(i=>Renderer(engine,i).forceRenderingOff),"crowded visible cohort restores all 65 native renderers immediately despite zero nonurgent budget N"+interval);
        Set(engine,"stagedPath",false);Set(host,"HideBudget",Config(16));Check((int)et.GetProperty("StagedHideBudget",flags).GetValue(engine,null)==16,"full N1/diagnostic path retains the configured cap");
        Call(engine,"RestoreAll");
    }
    var result="STAGED_ENGINE_NATIVE_PASS checks="+checks+"; N1..4 actual ConsumeRetained, interleaved classification/native flags, once-per-source proof, retained pumping, age/duplicate/old-source fail-open, captured metadata/unsent revocation/late membership, reparent, freeze/generation/cadence cutover; N2..4 mature-wave admission/hide-attempt caps, same-frame budget sharing, gap-frame draining and 65-renderer urgent reveal without a nonurgent cap. CPU/native only; no GPU or performance acceptance.";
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
