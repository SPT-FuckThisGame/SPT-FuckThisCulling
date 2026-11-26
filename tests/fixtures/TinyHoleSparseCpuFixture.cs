// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var modPaths=a.GetType("FuckThisCulling.ModPaths",true);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
var objects=new List<GameObject>();
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the CPU paths read through a null fallback.
    var settings=KitSettings(a,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("PreservedShadowRadius",0f),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("StartupHideWarmupSeconds",0f),("StaticBoundsPadding",-1f),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("PreservedShadowMinDiameter",0f));
    var host=KitHost(a,null,"D");KitSet(modPaths,"_pluginDir","@@OUT@@/coverage-trace-fixture");
    return KitEngine(a,capacity,settings,host,null);
}
// The detail mode lives in the immutable CoverageCapture QueryBoxes holds: rewrite the snapshot with the wanted mode.
void DetailMode(object engine,int mode)
{
    var boxes=KitBoxes(engine);var coverage=KitGet(boxes,"_coverage");KitSet(coverage,"DetailMode",mode);KitSet(boxes,"_coverage",coverage);
}

var outcomes=new List<string>();
try
{
    foreach(bool gpu in new[]{true})
    {
        var engine=Engine(260);var cfg=KitSettingsOf(engine);KitSet(KitGet(cfg,"StableQueries"),"_typedValue",3);KitSet(KitGet(cfg,"StabilizeTinyHoles"),"_typedValue",true);DetailMode(engine,2);
        KitSet(KitPipeline(engine),"_compactWords",69);KitSet(KitPipeline(engine),"_dirtyMaskWords",3);KitSet(KitPipeline(engine),"_words",73);KitSet(KitDecoder(engine),"_lastDecodedToken",-1);
        var go=Cube("HiZ tiny-hole memory cube "+gpu);var renderer=go.GetComponent<MeshRenderer>();KitAddCandidate(engine,renderer);
        int token=0;uint previousRaw=0;var cache=KitGet(engine,"_deltaCache");
        object Packet(byte raw,Vector3 position=default(Vector3),bool mask=true)
        {
            var slot=KitNewQuerySlot(engine);int prior=token;KitSet(slot,"token",++token);KitSet(slot,"generation",1);
            var data=new uint[gpu?73:69];data[4]=raw;if(gpu){data[69]=(uint)prior;data[70]=mask?1u:0;}
            KitSet(slot,"data",data);KitSet(slot,"position",position);KitSet(slot,"rotation",Quaternion.identity);KitSet(slot,"queryProjection",Matrix4x4.identity);
            KitSnapshotCoverage(engine,slot);((Array)KitGet(KitPipeline(engine),"_slots")).SetValue(slot,0);previousRaw=raw;return slot;
        }
        void Consume(object slot){KitSet(engine,"_retained",slot);KitSet(KitScheduler(engine),"_budgetFrame",-1);KitCallAny(engine,"ConsumeRetained","");}
        void Step(byte raw,Vector3 position=default(Vector3)){Consume(Packet(raw,position));}
        int Held()=>(int)KitGetAny(engine,"TinyHoleHeldVisible");
        int State()=>(byte)KitCall(cache,"GetRawState",0);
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
            long writes=(long)KitGetAny(engine,"StateWrites"),resets=(long)KitGetAny(engine,"ClassificationResets");
            for(int n=0;n<64;n++){Step((byte)((n&1)==0?133:0));Check((int)KitGetAny(engine,"ActionableRenderers")==0,"alternating hole no longer requeues proof "+gpu+" "+n);}
            Check((long)KitGetAny(engine,"StateWrites")==writes&&(long)KitGetAny(engine,"ClassificationResets")==resets,"stationary memory never rewrites flags or resets registry "+gpu);
            Check(KitWaitingCount(engine)==0,"stationary disproved hole has no waiting proof "+gpu);
            // Raw GPU state stays 1 while reason33 changes to definite depth1.
            Step(133);Step(1);Step(1);Step(1);
            Check(Held()==0&&renderer.forceRenderingOff,"definite depth immediately clears memory and normal proof hides "+gpu);
            Step(0);Check(!renderer.forceRenderingOff,"ordinary visible still immediately restores "+gpu);
            // The initial reason-only definite1 -> approximate1 must be observed in full scans too.
            Step(1);Step(133);Step(0);Step(133);
            Check(Held()==1&&!renderer.forceRenderingOff&&KitWaitingCount(engine)==0,"reason-only approximate claim and contradiction are remembered "+gpu);
            var moved=new Vector3(.02f,0,0);writes=(long)KitGetAny(engine,"StateWrites");Step(133,moved);
            Check(Held()==0&&(long)KitGetAny(engine,"StateWrites")==writes,"moving resets only sparse tiny memory without restoring renderer state "+gpu);
            Step(133,moved);Step(133,moved);Check(renderer.forceRenderingOff,"new pose allows fresh approximate proof "+gpu);
            Step(0,moved);Step(133,moved);Check(Held()==1&&!renderer.forceRenderingOff,"new pose contradiction reestablishes memory "+gpu);
            var guarded=Packet(133,moved,false);KitCall(KitLifecycle(engine),"Invalidate",0);Consume(guarded);
            Check(Held()==0&&!renderer.forceRenderingOff,"geometry invalidation clears memory and uncertainty reveals "+gpu);
            if(gpu)Check((int)KitGetAny(engine,"ScannedWords")==1&&(int)KitGetAny(engine,"ScanRepairWords")==1,"current guard repairs exactly one word "+gpu);
            Consume(Packet(133,moved,false));
            if(gpu)Check((int)KitGetAny(engine,"ScannedWords")==1&&(int)KitGetAny(engine,"ScanRepairWords")==1,"next zero-mask packet repairs canonical state "+gpu);
            Step(0,moved);Step(133,moved);Check(Held()==1,"guarded candidate can acquire new memory "+gpu);
            KitSet(KitGet(cfg,"StabilizeTinyHoles"),"_typedValue",false);Step(133,moved);Step(133,moved);Step(133,moved);
            Check(Held()==0&&renderer.forceRenderingOff,"opt-out revisits held lanes and restores prior policy "+gpu);
            outcomes.Add((gpu?"GPU sparse":"CPU full")+" verified");
        }
        finally{KitRestoreAll(engine);}
    }
    var ct=a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache");var sparse=Activator.CreateInstance(ct,flags,null,new object[]{260},null);
    for(int i=0;i<260;i++)KitCall(sparse,"Configure",i,(byte)(i%3),true);KitCall(sparse,"EnableActionFiltering");KitCall(sparse,"PrimeOutside");
    var data=new uint[73];for(int i=4;i<69;i++)data[i]=0x01010101u;KitCall(sparse,"Update",data,4);
    // The same word occurs in all four sources. It must be processed once, preserving tail/other lanes.
    data[4]=0x01010102u;data[70]=1;KitCall(sparse,"Invalidate",0);KitCall(sparse,"MarkGpuRepair",0);
    Check((bool)KitCall(sparse,"UpdateGpuMask",data,70,4),"forced+GPU+repair union stays sparse");
    Check((int)ct.GetProperty("ScannedWords",flags).GetValue(sparse)==1&&(int)ct.GetProperty("ChangedCount",flags).GetValue(sparse)==1,"overlapping word sources deduplicate exactly");
    Check((int)ct.GetProperty("LastForcedWords",flags).GetValue(sparse)==1,"forced word attribution retained");KitCall(sparse,"AdvanceGpuRepairs");
    data[4]=0x01010101u;data[70]=0;KitCall(sparse,"UpdateGpuMask",data,70,4);
    Check((int)ct.GetProperty("ScannedWords",flags).GetValue(sparse)==1&&(byte)KitCall(sparse,"GetRawState",0)==1,"prior repair revisits unchanged GPU predecessor");KitCall(sparse,"AdvanceGpuRepairs");
    KitCall(sparse,"UpdateGpuMask",data,70,4);Check((int)ct.GetProperty("ScannedWords",flags).GetValue(sparse)==0,"repair carry expires after one following query");
    KitCall(sparse,"Invalidate",259);KitCall(sparse,"UpdateGpuMask",data,70,4);Check((int)ct.GetProperty("ScannedWords",flags).GetValue(sparse)==1,"last packed lane force remains sparse");
    KitCall(sparse,"Invalidate",0);KitCall(sparse,"MarkGpuRepair",4);KitCall(sparse,"Reset");KitCall(sparse,"PrimeOutside");
    for(int i=4;i<69;i++)data[i]=0x03030303u;KitCall(sparse,"UpdateGpuMask",data,70,4);Check((int)ct.GetProperty("ScannedWords",flags).GetValue(sparse)==0,"reset clears every sparse metadata source");
    string result="TINY_HOLE_SPARSE_CPU_PASS checks="+checks+"; "+string.Join(", ",outcomes)+"; reason36 same-state claim-history reset and held-visible recovery, reason34/state3+state0 and reason35/state2 non-claim isolation, alternating approximate proof, reason-only depth recovery, motion/geometry/opt-out, immutable sparse word union, carry/tail/reset. Native flags tested; no client acceptance claim.";
    System.IO.File.WriteAllText("@@OUT@@/tiny-hole-sparse-cpu.txt",result);return result;
}
finally{KitSet(modPaths,"_pluginDir",null);foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
