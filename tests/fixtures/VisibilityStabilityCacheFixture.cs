// CPU-only cache checks plus live-policy lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches or scene stepping.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var type=assembly.GetType("FuckThisCulling.VisibilityDeltaCache",true);
var update=type.GetMethod("Update",flags);var setIgnored=type.GetMethod("SetOcclusionIgnored",flags);var reset=type.GetMethod("Reset",flags);var invalidate=type.GetMethod("Invalidate",flags);
if(setIgnored==null)throw new Exception("Build the new cache primitive before running this fixture.");
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Visibility stability cache fixture: "+why);}
object Cache(int n)=>Activator.CreateInstance(type,flags,null,new object[]{n},null);
int Value(object cache,string name)=>(int)type.GetProperty(name,flags).GetValue(cache);
void Ignore(object cache,int index,bool ignored)=>setIgnored.Invoke(cache,new object[]{index,ignored});
void Invalid(object cache,int index)=>invalidate.Invoke(cache,new object[]{index});
byte Canonical(int raw,bool ignored)=>(byte)(ignored&&raw<2?0:raw);
uint[] Pack(byte[] states,int offset,int salt)
{
    var packed=new uint[offset+(states.Length+3)/4];for(int i=0;i<packed.Length;i++)packed[i]=unchecked(0xF4FCF8FCu+(uint)(salt*4));
    for(int i=0;i<states.Length;i++){int shift=(i&3)*8;uint reason=(uint)((i*11+salt)&63);packed[offset+i/4]=(packed[offset+i/4]&~(255u<<shift))|((reason<<2|states[i])<<shift);}return packed;
}
void Observe(object cache,uint[] packed,int offset,byte[] expected,byte[] previous,bool first,HashSet<int> forced=null)
{
    var original=(uint[])packed.Clone();update.Invoke(cache,new object[]{packed,offset});
    Check(original.SequenceEqual(packed),"source packed input is immutable");
    var indices=(int[])type.GetField("ChangedIndices",flags).GetValue(cache);var old=(byte[])type.GetField("PreviousStates",flags).GetValue(cache);var current=(byte[])type.GetField("CurrentStates",flags).GetValue(cache);
    int changes=0;var words=new HashSet<int>();
    for(int i=0;i<expected.Length;i++)if(first||expected[i]!=previous[i]||forced!=null&&forced.Contains(i))
    {
        Check(indices[changes]==i,"ordered changed index "+i);Check(current[changes]==expected[i],"current canonical state "+i);
        Check(old[changes]==(first||forced!=null&&forced.Contains(i)?255:previous[i]),"previous state/sentinel "+i);changes++;words.Add(i/4);
    }
    Check(Value(cache,"ChangedCount")==changes,"exact changed count");Check(Value(cache,"ExaminedWords")==words.Count,"exact examined-word count");
    Array.Copy(expected,previous,expected.Length);
}
// All16 masks and all256 combinations of four raw states, with varying reason bits.
for(int mask=0;mask<16;mask++)
{
    var cache=Cache(4);var previous=new byte[4];for(int lane=0;lane<4;lane++)Ignore(cache,lane,(mask&(1<<lane))!=0);
    for(int raw=0;raw<256;raw++)
    {
        var states=new byte[4];var expected=new byte[4];for(int lane=0;lane<4;lane++){states[lane]=(byte)((raw>>(lane*2))&3);expected[lane]=Canonical(states[lane],(mask&(1<<lane))!=0);}
        Observe(cache,Pack(states,4,raw+mask),4,expected,previous,raw==0);
    }
}
// Multiword/tail counts, every lane, empty caches, alternative offsets and invalid indices.
for(int n=0;n<=9;n++)for(int pattern=0;pattern<3;pattern++)
{
    var cache=Cache(n);var previous=new byte[n];var ignored=new bool[n];int offset=pattern==0?0:pattern==1?4:7;
    foreach(int invalidIndex in new[]{int.MinValue,-1,n,int.MaxValue}){Ignore(cache,invalidIndex,true);Ignore(cache,invalidIndex,false);Invalid(cache,invalidIndex);}
    for(int i=0;i<n;i++){ignored[i]=pattern==0||pattern==1&&(i&1)==0;Ignore(cache,i,ignored[i]);}
    for(int raw=0;raw<12;raw++)
    {
        var states=new byte[n];var expected=new byte[n];for(int i=0;i<n;i++){states[i]=(byte)((raw+i)%4);expected[i]=Canonical(states[i],ignored[i]);}
        Observe(cache,Pack(states,offset,raw*7),offset,expected,previous,raw==0);
    }
}
// Toggling forces one lane even when its effective state is already visible; duplicate calls do not.
for(int raw=0;raw<4;raw++)for(int lane=0;lane<7;lane++)
{
    var cache=Cache(7);var previous=new byte[7];var states=Enumerable.Repeat((byte)raw,7).ToArray();var expected=(byte[])states.Clone();
    Observe(cache,Pack(states,4,0),4,expected,previous,true);
    Ignore(cache,lane,true);expected[lane]=Canonical(raw,true);Observe(cache,Pack(states,4,1),4,expected,previous,false,new HashSet<int>{lane});
    Ignore(cache,lane,true);Observe(cache,Pack(states,4,17),4,expected,previous,false);
    Invalid(cache,lane);Observe(cache,Pack(states,4,18),4,expected,previous,false,new HashSet<int>{lane});
    Ignore(cache,lane,false);expected[lane]=(byte)raw;Observe(cache,Pack(states,4,19),4,expected,previous,false,new HashSet<int>{lane});
    Ignore(cache,lane,false);Observe(cache,Pack(states,4,20),4,expected,previous,false);
    Ignore(cache,lane,true);Ignore(cache,lane,false);Observe(cache,Pack(states,4,21),4,expected,previous,false,new HashSet<int>{lane});
}
// Guards must remain 2/3 while ignored; transitions into them still reach the consumer immediately.
{
    var cache=Cache(5);var previous=new byte[5];bool first=true;for(int i=0;i<5;i++)Ignore(cache,i,true);
    foreach(byte raw in new byte[]{1,0,2,3,1,3,2,0}){var states=Enumerable.Repeat(raw,5).ToArray();var expected=Enumerable.Repeat(Canonical(raw,true),5).ToArray();Observe(cache,Pack(states,4,raw),4,expected,previous,first);first=false;}
}
// Reset clears ignore masks and publishes a complete fresh uncanonicalized result.
{
    var cache=Cache(5);var previous=new byte[5];var states=Enumerable.Repeat((byte)1,5).ToArray();for(int i=0;i<5;i++)Ignore(cache,i,true);
    Observe(cache,Pack(states,4,0),4,new byte[5],previous,true);reset.Invoke(cache,null);Check(Value(cache,"ChangedCount")==0&&Value(cache,"ExaminedWords")==0,"reset counters");
    Observe(cache,Pack(states,4,1),4,states,previous,true);Observe(cache,Pack(states,4,2),4,states,previous,false);
    var tail=Pack(states,4,3);tail[5]^=0xFCFCFC00u;Observe(cache,tail,4,states,previous,false);
}
// Live slider/distance edits retire old proof without restoring currently owned geometry.
{
    EditorApplication.isPaused=true;
    Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
    var engineType=assembly.GetType("FuckThisCulling.VisibilityEngine",true);var hostType=assembly.GetType("FuckThisCulling.Plugin",true);
    var boxType=engineType.GetNestedType("Box",BindingFlags.NonPublic);var slotType=engineType.GetNestedType("Slot",BindingFlags.NonPublic);
    object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
    void Set(object o,string name,object value)=>o.GetType().GetField(name,flags).SetValue(o,value);
    object Get(object o,string name)=>o.GetType().GetField(name,flags).GetValue(o);
    object Call(object o,string name,params object[] args)=>o.GetType().GetMethod(name,flags).Invoke(o,args);
    var generic=AppDomain.CurrentDomain.GetAssemblies().Select(x=>x.GetType("BepInEx.Configuration.ConfigEntry`1")).First(x=>x!=null);
    object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
    object Engine()
    {
        var h=Empty(hostType);Set(h,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode"),"D"));Set(h,"debugSetting",Config(false));
        foreach(string name in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(h,name,Config(true));
        Set(h,"KeepShadows",Config(false));Set(h,"CoverJitterCycle",Config(false));Set(h,"StableQueries",Config(1));
        Set(h,"BoundsScale",Config(1.05f));Set(h,"BoundsPadding",Config(.75f));Set(h,"HideBudget",Config(256));Set(h,"DisabledCheckBudget",Config(32));
        var e=Empty(engineType);Set(e,"host",h);Set(e,"pc",Activator.CreateInstance(assembly.GetType("FuckThisCulling.PcGeometryGate"),true));
        Set(e,"mask",-1);Set(e,"registryReady",true);Set(e,"generation",7);Set(e,"pendingHead",-1);Set(e,"pendingTail",-1);Set(e,"budgetFrame",-1);Set(e,"coverageFrame",-1);
        foreach(string name in new[]{"entries","owned","desired","retry","waiting","levels","rendererIndex","ownerEntries","scanSeen","dynamicEntries","dirtyBounds","freeDynamicEntries","ownerQueue","queuedOwners","retiredOwners","activationDeadline","stableVisible"})
        {var field=engineType.GetField(name,flags);field.SetValue(e,Activator.CreateInstance(field.FieldType));}
        foreach(string name in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(e,name,new int[3]);
        Set(e,"boxes",Array.CreateInstance(boxType,260));Set(e,"applyQueue",new int[260]);Set(e,"slots",Array.CreateInstance(slotType,3));Set(e,"snapshot",Activator.CreateInstance(slotType,true));
        Set(e,"deltaCache",Cache(260));Set(e,"compactWords",69);Set(e,"dirtyMaskWords",3);Set(e,"lastDecodedToken",-1);return e;
    }
    // Lower/raise/disable/enable share, lower/raise distance alone, then both in one edit.
    var policies=new float[,]{{50,50,10,50},{10,50,75,50},{75,50,0,50},{0,50,75,50},{75,50,75,25},{75,25,75,100},{75,100,10,25}};
    foreach(bool gpuMask in new[]{false,true})
    for(int policy=0;policy<policies.GetLength(0);policy++)
    {
        var engine=Engine();var host=Get(engine,"host");var cache=Get(engine,"deltaCache");var objects=new List<GameObject>();
        var commands=new UnityEngine.Rendering.CommandBuffer{name="visible-share policy fixture"};Set(engine,"renderCommands",commands);
        try
        {
            var renderers=new List<MeshRenderer>();
            for(int i=0;i<3;i++)
            {
                var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name="HiZ policy cache "+policy+" "+(gpuMask?"GPU mask":"CPU packed")+" lane "+i;objects.Add(go);
                var renderer=go.GetComponent<MeshRenderer>();renderers.Add(renderer);Call(engine,"AddCandidate",renderer,go.GetComponent<MeshFilter>(),renderer.sharedMaterials);
            }
            var entries=(System.Collections.IList)Get(engine,"entries");var ownedEntry=entries[0];var queuedEntry=entries[1];var stableEntry=entries[2];
            object Packet(int token)
            {
                var slot=Activator.CreateInstance(slotType,true);Set(slot,"token",token);Set(slot,"generation",Get(engine,"generation"));
                Set(slot,"rotation",Quaternion.identity);Set(slot,"queryProjection",Matrix4x4.identity);return slot;
            }
            var oldPacket=Packet(99);Set(engine,"retained",oldPacket);var oldData=new uint[73];oldData[4]=1;
            Call(engine,"ConsumeData",oldData,false);
            Check(renderers[0].forceRenderingOff&&(bool)Get(ownedEntry,"owned"),"policy "+policy+" starts with an actual owned hide");
            Set(host,"StableQueries",Config(3));Set(engine,"detailMode",2);
            Call(cache,"SetTinyHoleFiltering",true);oldData[4]=0x00008501u;Call(cache,"Update",oldData,4);oldData[4]=1;Call(cache,"Update",oldData,4);
            Check((int)Get(cache,"tinyHeld")==1&&(int)Get(cache,"tinyTouchedCount")>0,"policy "+policy+" seeds contradicted tiny-hole history");
            Call(engine,"AddDesired",1);Set(queuedEntry,"admitted",true);Call(engine,"QueueHide",1);
            Call(engine,"AddDesired",2);Call(engine,"AddWaiting",2);
            ((List<int>)Get(engine,"stableVisible")).Add(2);Set(stableEntry,"stabilityIndex",0);Ignore(cache,2,true);
            Set(engine,"stabilityViewValid",true);Set(engine,"stabilityEnabled",true);Set(engine,"stableViewSamples",12);Set(engine,"tinyViewValid",true);
            Call(cache,"MarkGpuRepair",0);Call(cache,"AdvanceGpuRepairs");Call(cache,"MarkGpuRepair",4);
            var slots=(Array)Get(engine,"slots");var busyPacket=Packet(100);Set(oldPacket,"ready",true);Set(busyPacket,"ready",true);Set(busyPacket,"busy",true);
            slots.SetValue(oldPacket,0);slots.SetValue(busyPacket,1);
            var snapshot=Get(engine,"snapshot");((HashSet<int>)Get(snapshot,"invalidatedEntries")).Add(2);
            Set(engine,"snapshotActive",true);Set(engine,"nextSlice",2);Set(engine,"consumedCycle",99);Set(engine,"consumedSliceMask",1);Set(engine,"consumedSliceCount",3);Set(engine,"consumedCycleValid",true);Set(engine,"lastRangeConsumeFrame",Time.frameCount);
            var ranges=new bool[3];Set(engine,"rangeNeedsScan",ranges);var phases=new long[]{41,42,43};Set(engine,"phaseLastSeen",phases);Set(engine,"phaseCoverageFloor",41L);
            Set(engine,"lastDecodedToken",99);Set(engine,"lastConsumed",99);Set(engine,"admissionToken",99);Set(engine,"applied",true);Set(engine,"nextQueryFrame",Time.frameCount+100);
            commands.SetGlobalFloat(Shader.PropertyToID("VisibilityPolicyFixture"),1f);
            Check((bool)Get(queuedEntry,"pending")&&(bool)Get(stableEntry,"waiting")&&commands.sizeInBytes>0,"policy "+policy+" seeds pending hide, proof and queued commands");
            Set(host,"DecalVisibleSharePercent",Config(policies[policy,0]));Set(host,"DecalMinimumDistanceMetres",Config(policies[policy,1]));
            long writes=(long)Get(engine,"StateWrites"),restores=(long)Get(engine,"RestoreTransitions"),resets=(long)Get(engine,"ClassificationResets");
            var oldShadow=renderers[0].shadowCastingMode;bool oldEnabled=renderers[0].enabled;int oldCommandBytes=commands.sizeInBytes;
            void Unchanged(string stage)
            {
                Check((int)Get(engine,"generation")==7&&!(bool)Get(engine,"classificationInvalid")&&ReferenceEquals(Get(engine,"retained"),oldPacket),stage+" keeps packet generation/classification");
                Check((bool)Get(oldPacket,"ready")&&(bool)Get(busyPacket,"ready")&&(int)Get(engine,"lastDecodedToken")==99&&(int)Get(engine,"lastConsumed")==99&&(bool)Get(engine,"applied"),stage+" keeps ready/predecessor/applied state");
                Check((bool)Get(engine,"snapshotActive")&&ReferenceEquals(Get(engine,"rangeNeedsScan"),ranges)&&ranges.All(x=>!x)&&(int)Get(engine,"nextSlice")==2,stage+" keeps staged scans without replacement");
                Check((bool)Get(queuedEntry,"pending")&&(int)Get(engine,"pendingCount")==1&&((List<int>)Get(engine,"stableVisible")).Count==1&&(int)Get(cache,"tinyHeld")==1,stage+" keeps pending/stability/tiny-hole evidence");
                Check(ReferenceEquals(Get(engine,"phaseLastSeen"),phases)&&phases.SequenceEqual(new long[]{41,42,43})&&(long)Get(engine,"phaseCoverageFloor")==41&&(int)Get(engine,"nextQueryFrame")==Time.frameCount+100&&commands.sizeInBytes==oldCommandBytes,stage+" keeps phase/cadence/commands");
            }
            Call(engine,"SyncDecalPolicy");Unchanged("first observation "+policy);
            Check((bool)Get(engine,"decalPolicyObserved")&&(float)Get(engine,"decalVisibleSharePercent")==policies[policy,0]&&(float)Get(engine,"decalMinimumDistanceMetres")==policies[policy,1],"first observation stores both settings "+policy);
            Call(engine,"SyncDecalPolicy");Unchanged("identical values "+policy);
            Set(host,"DecalVisibleSharePercent",Config(policies[policy,2]));Set(host,"DecalMinimumDistanceMetres",Config(policies[policy,3]));
            Call(engine,"SyncDecalPolicy");
            Check((int)Get(engine,"generation")==8&&(bool)Get(engine,"classificationInvalid")&&(long)Get(engine,"ClassificationResets")==resets,"policy "+policy+" defers classification reset and increments generation exactly once");
            Check((float)Get(engine,"decalVisibleSharePercent")==policies[policy,2]&&(float)Get(engine,"decalMinimumDistanceMetres")==policies[policy,3],"policy "+policy+" observes both edited values");
            Check(Get(engine,"retained")==null&&!(bool)Get(oldPacket,"ready")&&!(bool)Get(busyPacket,"ready")&&(bool)Get(busyPacket,"busy"),"policy "+policy+" retires ready/retained packets without recycling in-flight work");
            Check((int)Get(engine,"lastDecodedToken")==-1&&(int)Get(engine,"lastConsumed")==-1&&!(bool)Get(engine,"applied")&&commands.sizeInBytes==0,"policy "+policy+" invalidates predecessor/applied state and recorded commands");
            Check(!(bool)Get(engine,"snapshotActive")&&(int)Get(engine,"nextSlice")==0&&((HashSet<int>)Get(snapshot,"invalidatedEntries")).Count==0,"policy "+policy+" aborts staged source and clears its invalidations");
            Check((int)Get(engine,"consumedCycle")==-1&&(int)Get(engine,"consumedSliceMask")==0&&(int)Get(engine,"consumedSliceCount")==0&&!(bool)Get(engine,"consumedCycleValid")&&(int)Get(engine,"lastRangeConsumeFrame")==-1,"policy "+policy+" rejects old staged-cycle evidence");
            Check(ReferenceEquals(Get(engine,"rangeNeedsScan"),ranges)&&ranges.All(x=>x),"policy "+policy+" forces every staged range to scan");
            Check(((List<int>)Get(engine,"stableVisible")).Count==0&&(int)Get(stableEntry,"stabilityIndex")==-1&&!(bool)Get(engine,"stabilityViewValid")&&!(bool)Get(engine,"stabilityEnabled")&&(int)Get(engine,"stableViewSamples")==0&&(int)Get(cache,"ignoredWordCount")==0,"policy "+policy+" clears stationary stability and its ignore mask");
            Check((int)Get(cache,"tinyHeld")==0&&(int)Get(cache,"tinyTouchedCount")==0&&!(bool)Get(engine,"tinyViewValid"),"policy "+policy+" clears sparse tiny-hole history and view");
            Check(phases.All(x=>x==0)&&(long)Get(engine,"phaseCoverageFloor")==0&&(bool)Get(engine,"holdNewOcclusion")&&(int)Get(engine,"nextQueryFrame")==Time.frameCount,"policy "+policy+" requires fresh coverage and schedules an immediate query");
            Check(!(bool)Get(queuedEntry,"pending")&&(int)Get(queuedEntry,"pendingPrevious")==-1&&(int)Get(queuedEntry,"pendingNext")==-1&&(int)Get(engine,"pendingCount")==0&&(int)Get(engine,"pendingHead")==-1&&(int)Get(engine,"pendingTail")==-1,"policy "+policy+" cancels the old pending hide");
            Check(renderers[0].forceRenderingOff&&renderers[0].enabled==oldEnabled&&renderers[0].shadowCastingMode==oldShadow&&(bool)Get(ownedEntry,"owned")&&((List<int>)Get(engine,"owned")).SequenceEqual(new[]{0})&&(long)Get(engine,"StateWrites")==writes&&(long)Get(engine,"RestoreTransitions")==restores,"policy "+policy+" preserves actual renderer flags and ownership without restore writes");
            Call(engine,"SyncDecalPolicy");Call(engine,"SyncDecalPolicy");
            Check((int)Get(engine,"generation")==8&&(long)Get(engine,"ClassificationResets")==resets,"policy "+policy+" unchanged edited values do not invalidate again");
            Call(engine,"PumpSuppression",false);
            Check(!renderers[1].forceRenderingOff&&!(bool)Get(queuedEntry,"pending"),"policy "+policy+" cannot drain a canceled old-policy hide before a fresh packet");
            void PollPolicy(string stage,bool resetDone)
            {
                long clock=(long)Get(engine,"confirmationClock");int desiredCount=((List<int>)Get(engine,"desired")).Count,waitingCount=((List<int>)Get(engine,"waiting")).Count,ownedCount=((List<int>)Get(engine,"owned")).Count,pendingCount=(int)Get(engine,"pendingCount");
                Call(engine,"SyncDecalPolicy");Call(engine,"SyncDecalPolicy");
                Check((int)Get(engine,"generation")==8&&(bool)Get(engine,"classificationInvalid")==!resetDone&&(long)Get(engine,"ClassificationResets")==resets+(resetDone?1:0),stage+" unchanged polling keeps exactly one generation cutover/reset");
                Check((long)Get(engine,"confirmationClock")==clock&&((List<int>)Get(engine,"desired")).Count==desiredCount&&((List<int>)Get(engine,"waiting")).Count==waitingCount&&((List<int>)Get(engine,"owned")).Count==ownedCount&&(int)Get(engine,"pendingCount")==pendingCount,stage+" unchanged polling preserves proof, admission and ownership");
            }
            void FreshPacket(int token,uint packed,int predecessor,uint changedWords)
            {
                var packet=Packet(token);var data=new uint[73];data[3]=(uint)token;data[4]=packed;data[69]=(uint)predecessor;data[70]=changedWords;
                Set(packet,"data",data);Call(engine,"SnapshotCoverage",packet);Set(engine,"retained",packet);Set(engine,"budgetFrame",-1);
            }
            void ProofState(int sample,string stage)
            {
                bool admitted=sample==3;
                Check((int)Get(engine,"EffectiveConfirmationQueries")==3&&(long)Get(engine,"confirmationClock")==sample&&((List<int>)Get(engine,"desired")).OrderBy(x=>x).SequenceEqual(new[]{0,1,2}),stage+" keeps all occluded lanes desired and advances one of three required samples");
                Check((bool)Get(ownedEntry,"desired")&&(bool)Get(ownedEntry,"admitted")&&(bool)Get(ownedEntry,"owned")&&!(bool)Get(ownedEntry,"waiting")&&!(bool)Get(ownedEntry,"pending")&&renderers[0].forceRenderingOff,stage+" preserves the pre-edit owned lane");
                foreach(var entry in new[]{queuedEntry,stableEntry})
                    Check((bool)Get(entry,"desired")&&(bool)Get(entry,"waiting")==!admitted&&(bool)Get(entry,"admitted")==admitted&&(bool)Get(entry,"owned")==admitted&&!(bool)Get(entry,"pending")&&(int)Get(entry,"occludedSamples")==(admitted?3:1)&&(long)Get(entry,"confirmationDeadline")==3,stage+" reason33/reason39 waits twice and admits only on its third fresh sample");
                Check(((List<int>)Get(engine,"waiting")).Count==(admitted?0:2)&&((List<int>)Get(engine,"owned")).Count==(admitted?3:1)&&(int)Get(engine,"pendingCount")==0&&(int)Get(engine,"pendingHead")==-1&&(int)Get(engine,"pendingTail")==-1&&renderers[1].forceRenderingOff==admitted&&renderers[2].forceRenderingOff==admitted,stage+" has exact waiting/owned counts and no stranded pending hide");
                Check((long)Get(engine,"StateWrites")==writes+(admitted?2:0)&&(long)Get(engine,"RestoreTransitions")==restores&&(int)Get(cache,"tinyHeld")==0,stage+" neither restores owned geometry nor disproves uncontradicted tiny-hole occlusion");
            }
            Set(engine,"gpuChanges",gpuMask);
            long fallbacks=(long)Get(engine,"GpuMaskFallbacks"),maskQueries=(long)Get(engine,"GpuMaskQueries");
            // Lane1 is reason33/state1 (0x85), lane2 reason39/state1 (0x9D).
            // The first empty GPU mask claims the old predecessor; later empty masks have the exact current predecessor.
            for(int sample=1;sample<=3;sample++)
            {
                string stage="policy "+policy+" "+(gpuMask?"GPU mask":"CPU packed")+" sample "+sample;
                FreshPacket(100+sample,0x009D8501u,sample==1?99:99+sample,0);
                PollPolicy(stage+" before consume",sample>1);
                if(sample==1)Check((bool)Get(engine,"holdNewOcclusion"),stage+" starts with the real cutover hold");
                Call(engine,"ConsumeRetained","");
                Check(!(bool)Get(engine,"holdNewOcclusion")&&(int)Get(engine,"admissionToken")==100+sample&&(int)Get(engine,"lastDecodedToken")==100+sample&&(int)Get(engine,"lastConsumed")==100+sample,stage+" accepted retained consumption releases the hold and records the fresh token");
                PollPolicy(stage+" after consume",true);ProofState(sample,stage);
                Check((long)Get(engine,"GpuMaskFallbacks")==fallbacks+(gpuMask?1:0)&&(long)Get(engine,"GpuMaskQueries")==maskQueries+(gpuMask?sample-1:0),stage+" selects full first decode then consecutive empty-mask proof without another fallback");
                if(sample==1)
                {
                    Check(Value(cache,"ChangedCount")==3&&((byte[])Get(cache,"PreviousStates")).Take(3).All(x=>x==255),stage+" ignores the old predecessor and publishes every eligible lane as fresh");
                    Check(((uint[])Get(cache,"gpuRepairs")).All(x=>x==0)&&((uint[])Get(cache,"previousGpuRepairs")).All(x=>x==0)&&(int)Get(cache,"tinyHeld")==0,stage+" resets sparse repair and contradicted tiny metadata");
                }
                else Check(Value(cache,"ChangedCount")==0&&(int)Get(engine,"ActionableRenderers")==0&&(!gpuMask||(int)Get(engine,"ScannedWords")==0),stage+" unchanged raw packets advance proof without classification changes or GPU dirty words");
                PollPolicy(stage+" before duplicate",true);Call(engine,"ConsumeRetained","");PollPolicy(stage+" after duplicate",true);ProofState(sample,stage+" duplicate");
                Check((long)Get(engine,"GpuMaskFallbacks")==fallbacks+(gpuMask?1:0)&&(long)Get(engine,"GpuMaskQueries")==maskQueries+(gpuMask?sample-1:0),stage+" retained duplicate neither decodes again nor advances proof");
            }
            FreshPacket(104,0,103,1);PollPolicy("before visible contradiction "+policy,true);Call(engine,"ConsumeRetained","");
            Check(renderers.All(r=>!r.forceRenderingOff)&&entries.Cast<object>().All(e=>!(bool)Get(e,"owned")&&!(bool)Get(e,"desired")&&!(bool)Get(e,"admitted")&&!(bool)Get(e,"waiting")&&!(bool)Get(e,"pending"))&&((List<int>)Get(engine,"owned")).Count==0&&((List<int>)Get(engine,"desired")).Count==0&&((List<int>)Get(engine,"waiting")).Count==0&&(int)Get(engine,"pendingCount")==0&&(long)Get(engine,"RestoreTransitions")==restores+3,"policy "+policy+" fresh visible contradiction immediately reveals every owned lane and cancels its proof");
            Call(engine,"PumpSuppression",false);PollPolicy("after visible contradiction "+policy,true);
            Check(renderers.All(r=>!r.forceRenderingOff)&&(int)Get(cache,"tinyHeld")==1,"policy "+policy+" visible contradiction stays revealed and deliberately disproves reason33 for this view");
            FreshPacket(105,0x009D8501u,104,1);PollPolicy("before contradicted reocclusion "+policy,true);Call(engine,"ConsumeRetained","");PollPolicy("after contradicted reocclusion "+policy,true);
            Check((int)Get(cache,"tinyHeld")==1&&!(bool)Get(queuedEntry,"desired")&&!(bool)Get(queuedEntry,"waiting")&&!(bool)Get(queuedEntry,"admitted")&&!(bool)Get(queuedEntry,"pending")&&!(bool)Get(queuedEntry,"owned")&&!renderers[1].forceRenderingOff,"policy "+policy+" genuinely contradicted reason33 intentionally stays visible rather than becoming an admission candidate");
            Check((bool)Get(stableEntry,"desired")&&(bool)Get(stableEntry,"waiting")&&!(bool)Get(stableEntry,"admitted")&&!(bool)Get(stableEntry,"pending")&&!(bool)Get(stableEntry,"owned")&&(int)Get(stableEntry,"occludedSamples")==1&&!renderers[2].forceRenderingOff,"policy "+policy+" reason39 still starts normal fresh proof after immediate reveal");
        }
        finally{Call(engine,"RestoreAll");commands.Release();foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
    }
}
var result="VISIBILITY_STABILITY_CACHE_FIXTURE_PASS checks="+checks+" version="+assembly.GetName().Version+"; exhaustive masks/states, guards, tails, reasons, immutable input, toggles/idempotence/invalidation/reset; live share/distance first-observation/idempotence, single-generation cutover/reset, retained/ready/staged/predecessor/stability/tiny/queue invalidation, real retained hold recovery, preserved owned flags, unchanged reason33/reason39 three-sample admission across CPU packed/empty GPU masks, duplicate-token proof rejection, immediate all-owned reveal and intentional later tiny-hole disproof. CPU-only; no client performance claim.";
System.IO.File.WriteAllText("@@OUT@@/visibility-stability-cache-fixture.txt",result);return result;
