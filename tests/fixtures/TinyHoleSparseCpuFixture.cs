// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=a.GetType("FuckThisCulling.Plugin",true);var boxType=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
// Each explicit refresh models a fresh game frame; shared-frame budgets have a separate fixture.
object Call(object o,string n,params object[] args){if(n=="RefreshCoverage")Set(o,"_coverageFrame",-1);return o.GetType().GetMethod(n,flags).Invoke(o,args);}
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    var h=Empty(ht);Set(h,"<Mode>k__BackingField",Enum.Parse(a.GetType("FuckThisCulling.TestMode"),"D"));
    Set(h,"_debugSetting",Config(false));Set(h,"<Directory>k__BackingField","@@OUT@@/coverage-trace-fixture");
    foreach(string n in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(h,n,Config(true));
    Set(h,"KeepShadows",Config(false));Set(h,"CoverJitterCycle",Config(false));Set(h,"StableQueries",Config(1));Set(h,"BoundsScale",Config(1.05f));Set(h,"BoundsPadding",Config(.75f));Set(h,"HideBudget",Config(256));Set(h,"MaxExternalStatusChecksPerFrame",Config(32));
    var engine=Empty(et);Set(engine,"_host",h);Set(engine,"_pc",Activator.CreateInstance(a.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate"),true));Set(engine,"_mask",-1);Set(engine,"_registryReady",true);Set(engine,"_generation",1);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);Set(engine,"_budgetFrame",-1);Set(engine,"_coverageFrame",-1);
    foreach(string n in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"}){var f=et.GetField(n,flags);f.SetValue(engine,Activator.CreateInstance(f.FieldType));}
    foreach(string n in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(engine,n,new int[3]);
    Set(engine,"_boxes",Array.CreateInstance(boxType,capacity));Set(engine,"_applyQueue",new int[capacity]);Set(engine,"_slots",Array.CreateInstance(slotType,3));Set(engine,"_deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),flags,null,new object[]{capacity},null));return engine;
}

var outcomes=new List<string>();
try
{
    foreach(bool gpu in new[]{true})
    {
        var engine=Engine(260);var host=Get(engine,"_host");Set(host,"StableQueries",Config(3));Set(host,"StabilizeTinyHoles",Config(true));Set(engine,"_detailMode",2);
        Set(engine,"_compactWords",69);Set(engine,"_dirtyMaskWords",3);Set(engine,"_words",73);Set(engine,"_lastDecodedToken",-1);
        var go=Cube("HiZ tiny-hole memory cube "+gpu);var renderer=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",renderer,go.GetComponent<MeshFilter>(),renderer.sharedMaterials);
        int token=0;uint previousRaw=0;var cache=Get(engine,"_deltaCache");
        object Packet(byte raw,Vector3 position=default(Vector3),bool mask=true)
        {
            var slot=Activator.CreateInstance(slotType,true);int prior=token;Set(slot,"token",++token);Set(slot,"generation",1);
            var data=new uint[gpu?73:69];data[4]=raw;if(gpu){data[69]=(uint)prior;data[70]=mask?1u:0;}
            Set(slot,"data",data);Set(slot,"position",position);Set(slot,"rotation",Quaternion.identity);Set(slot,"queryProjection",Matrix4x4.identity);
            Call(engine,"SnapshotCoverage",slot);((Array)Get(engine,"_slots")).SetValue(slot,0);previousRaw=raw;return slot;
        }
        void Consume(object slot){Set(engine,"_retained",slot);Set(engine,"_budgetFrame",-1);Call(engine,"ConsumeRetained","");}
        void Step(byte raw,Vector3 position=default(Vector3)){Consume(Packet(raw,position));}
        int Held()=>(int)et.GetProperty("TinyHoleHeldVisible",flags).GetValue(engine);
        int State()=>(byte)Call(cache,"GetRawState",0);
        try
        {
            Step((byte)(1|(33<<2)));Step((byte)(1|(36<<2)));Step(0);Step((byte)(1|(33<<2)));
            int state=State(),held=Held();
            Check(state==1&&held==0,"33/state1 -> 36/state1 -> 0/reason0 -> 33/state1 clears claim history; state="+state+" held="+held+" gpu="+gpu);
            Step((byte)(1|(33<<2)));Step(0);state=State();held=Held();
            Check(state==0&&held==1,"33/state1 -> 0/reason0 establishes held-visible precondition; state="+state+" held="+held+" gpu="+gpu);
            Step((byte)(1|(36<<2)));state=State();held=Held();
            Check(state==1&&held==0,"held-visible -> 36/state1 clears hold; state="+state+" held="+held+" gpu="+gpu);
            foreach(byte raw in new byte[]{(byte)(3|(34<<2)),(byte)(0|(34<<2)),(byte)(2|(35<<2))})
            {
                Step(raw);Step(0);Step((byte)(1|(33<<2)));state=State();held=Held();
                Check(state==1&&held==0,"reason"+(raw>>2)+"/state"+(raw&3)+" -> 0/reason0 -> 33/state1 never creates tiny history; state="+state+" held="+held+" gpu="+gpu);
            }
            Step(133);Step(0);Check(Held()==1&&!renderer.forceRenderingOff,"first contradicted approximate hole stays visible "+gpu);
            long writes=(long)Get(engine,"StateWrites"),resets=(long)Get(engine,"ClassificationResets");
            for(int n=0;n<64;n++){Step((byte)((n&1)==0?133:0));Check((int)Get(engine,"ActionableRenderers")==0,"alternating hole no longer requeues proof "+gpu+" "+n);}
            Check((long)Get(engine,"StateWrites")==writes&&(long)Get(engine,"ClassificationResets")==resets,"stationary memory never rewrites flags or resets registry "+gpu);
            Check(((System.Collections.IList)Get(engine,"_waiting")).Count==0,"stationary disproved hole has no waiting proof "+gpu);
            // Raw GPU state stays 1 while reason33 changes to definite depth1.
            Step(133);Step(1);Step(1);Step(1);
            Check(Held()==0&&renderer.forceRenderingOff,"definite depth immediately clears memory and normal proof hides "+gpu);
            Step(0);Check(!renderer.forceRenderingOff,"ordinary visible still immediately restores "+gpu);
            // The initial reason-only definite1 -> approximate1 must be observed in full scans too.
            Step(1);Step(133);Step(0);Step(133);
            Check(Held()==1&&!renderer.forceRenderingOff&&((System.Collections.IList)Get(engine,"_waiting")).Count==0,"reason-only approximate claim and contradiction are remembered "+gpu);
            var moved=new Vector3(.02f,0,0);writes=(long)Get(engine,"StateWrites");Step(133,moved);
            Check(Held()==0&&(long)Get(engine,"StateWrites")==writes,"moving resets only sparse tiny memory without restoring renderer state "+gpu);
            Step(133,moved);Step(133,moved);Check(renderer.forceRenderingOff,"new pose allows fresh approximate proof "+gpu);
            Step(0,moved);Step(133,moved);Check(Held()==1&&!renderer.forceRenderingOff,"new pose contradiction reestablishes memory "+gpu);
            var guarded=Packet(133,moved,false);Call(engine,"InvalidateEntry",0);Consume(guarded);
            Check(Held()==0&&!renderer.forceRenderingOff,"geometry invalidation clears memory and uncertainty reveals "+gpu);
            if(gpu)Check((int)Get(engine,"ScannedWords")==1&&(int)Get(engine,"ScanRepairWords")==1,"current guard repairs exactly one word "+gpu);
            Consume(Packet(133,moved,false));
            if(gpu)Check((int)Get(engine,"ScannedWords")==1&&(int)Get(engine,"ScanRepairWords")==1,"next zero-mask packet repairs canonical state "+gpu);
            Step(0,moved);Step(133,moved);Check(Held()==1,"guarded candidate can acquire new memory "+gpu);
            Set(host,"StabilizeTinyHoles",Config(false));Step(133,moved);Step(133,moved);Step(133,moved);
            Check(Held()==0&&renderer.forceRenderingOff,"opt-out revisits held lanes and restores prior policy "+gpu);
            outcomes.Add((gpu?"GPU sparse":"CPU full")+" verified");
        }
        finally{Call(engine,"RestoreAll");}
    }
    var ct=a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache");var sparse=Activator.CreateInstance(ct,flags,null,new object[]{260},null);
    for(int i=0;i<260;i++)Call(sparse,"Configure",i,(byte)(i%3),true);Call(sparse,"EnableActionFiltering");Call(sparse,"PrimeOutside");
    var data=new uint[73];for(int i=4;i<69;i++)data[i]=0x01010101u;Call(sparse,"Update",data,4);
    // The same word occurs in all four sources. It must be processed once, preserving tail/other lanes.
    data[4]=0x01010102u;data[70]=1;Call(sparse,"Invalidate",0);Call(sparse,"MarkGpuRepair",0);
    Check((bool)Call(sparse,"UpdateGpuMask",data,70,4),"forced+GPU+repair union stays sparse");
    Check((int)ct.GetProperty("ScannedWords",flags).GetValue(sparse)==1&&(int)ct.GetProperty("ChangedCount",flags).GetValue(sparse)==1,"overlapping word sources deduplicate exactly");
    Check((int)ct.GetProperty("LastForcedWords",flags).GetValue(sparse)==1,"forced word attribution retained");Call(sparse,"AdvanceGpuRepairs");
    data[4]=0x01010101u;data[70]=0;Call(sparse,"UpdateGpuMask",data,70,4);
    Check((int)ct.GetProperty("ScannedWords",flags).GetValue(sparse)==1&&(byte)Call(sparse,"GetRawState",0)==1,"prior repair revisits unchanged GPU predecessor");Call(sparse,"AdvanceGpuRepairs");
    Call(sparse,"UpdateGpuMask",data,70,4);Check((int)ct.GetProperty("ScannedWords",flags).GetValue(sparse)==0,"repair carry expires after one following query");
    Call(sparse,"Invalidate",259);Call(sparse,"UpdateGpuMask",data,70,4);Check((int)ct.GetProperty("ScannedWords",flags).GetValue(sparse)==1,"last packed lane force remains sparse");
    Call(sparse,"Invalidate",0);Call(sparse,"MarkGpuRepair",4);Call(sparse,"Reset");Call(sparse,"PrimeOutside");
    for(int i=4;i<69;i++)data[i]=0x03030303u;Call(sparse,"UpdateGpuMask",data,70,4);Check((int)ct.GetProperty("ScannedWords",flags).GetValue(sparse)==0,"reset clears every sparse metadata source");
    string result="TINY_HOLE_SPARSE_CPU_PASS checks="+checks+"; "+string.Join(", ",outcomes)+"; reason36 same-state claim-history reset and held-visible recovery, reason34/state3+state0 and reason35/state2 non-claim isolation, alternating approximate proof, reason-only depth recovery, motion/geometry/opt-out, immutable sparse word union, carry/tail/reset. Native flags tested; no client acceptance claim.";
    System.IO.File.WriteAllText("@@OUT@@/tiny-hole-sparse-cpu.txt",result);return result;
}
finally{foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
