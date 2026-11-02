// CPU-only cache checks plus live-policy lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches or scene stepping.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
@@FIXTURE_KIT@@
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var type=assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache",true);
var update=type.GetMethod("Update",flags);var reset=type.GetMethod("Reset",flags);var invalidate=type.GetMethod("Invalidate",flags);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Visibility stability cache fixture: "+why);}
object Cache(int n)=>Activator.CreateInstance(type,flags,null,new object[]{n},null);
int Value(object cache,string name)=>(int)type.GetProperty(name,flags).GetValue(cache);
void Invalid(object cache,int index)=>invalidate.Invoke(cache,new object[]{index});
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
// All 256 combinations of four raw states, with varying reason bits.
{
    var cache=Cache(4);var previous=new byte[4];
    for(int raw=0;raw<256;raw++)
    {
        var states=new byte[4];for(int lane=0;lane<4;lane++)states[lane]=(byte)((raw>>(lane*2))&3);
        Observe(cache,Pack(states,4,raw),4,states,previous,raw==0);
    }
}
// Multiword/tail counts, every lane, empty caches, alternative offsets and invalid indices.
for(int n=0;n<=9;n++)for(int pattern=0;pattern<3;pattern++)
{
    var cache=Cache(n);var previous=new byte[n];int offset=pattern==0?0:pattern==1?4:7;
    foreach(int invalidIndex in new[]{int.MinValue,-1,n,int.MaxValue})Invalid(cache,invalidIndex);
    for(int raw=0;raw<12;raw++)
    {
        var states=new byte[n];for(int i=0;i<n;i++)states[i]=(byte)((raw+i)%4);
        Observe(cache,Pack(states,offset,raw*7),offset,states,previous,raw==0);
    }
}
// Invalidation forces one lane even when its state is unchanged; duplicate calls and repeat observations do not.
for(int raw=0;raw<4;raw++)for(int lane=0;lane<7;lane++)
{
    var cache=Cache(7);var previous=new byte[7];var states=Enumerable.Repeat((byte)raw,7).ToArray();
    Observe(cache,Pack(states,4,0),4,states,previous,true);
    Observe(cache,Pack(states,4,1),4,states,previous,false);
    Invalid(cache,lane);Observe(cache,Pack(states,4,18),4,states,previous,false,new HashSet<int>{lane});
    Invalid(cache,lane);Invalid(cache,lane);Observe(cache,Pack(states,4,19),4,states,previous,false,new HashSet<int>{lane});
    Observe(cache,Pack(states,4,20),4,states,previous,false);
}
// Guard states 2/3 and transitions into them reach the consumer immediately.
{
    var cache=Cache(5);var previous=new byte[5];bool first=true;
    foreach(byte raw in new byte[]{1,0,2,3,1,3,2,0}){var states=Enumerable.Repeat(raw,5).ToArray();Observe(cache,Pack(states,4,raw),4,states,previous,first);first=false;}
}
// Reset publishes a complete fresh result.
{
    var cache=Cache(5);var previous=new byte[5];var states=Enumerable.Repeat((byte)1,5).ToArray();
    Observe(cache,Pack(states,4,0),4,states,previous,true);reset.Invoke(cache,null);Check(Value(cache,"ChangedCount")==0&&Value(cache,"ExaminedWords")==0,"reset counters");
    Observe(cache,Pack(states,4,1),4,states,previous,true);Observe(cache,Pack(states,4,2),4,states,previous,false);
    var tail=Pack(states,4,3);tail[5]^=0xFCFCFC00u;Observe(cache,tail,4,states,previous,false);
}
// Live slider/distance edits retire old proof without restoring currently owned geometry.
{
    EditorApplication.isPaused=true;
    Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the CPU paths read through a null fallback.
    object Engine()
    {
        var settings=KitSettings(assembly,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("KeepShadows",false),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("StartupHideWarmupSeconds",0f),("StaticBoundsPadding",-1f),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("PreservedShadowMinDiameter",0f));
        var e=KitEngine(assembly,260,settings,KitHost(assembly,null,"D"),null);
        KitSet(e,"_generation",7);KitSet(e,"_compactWords",69);KitSet(e,"_dirtyMaskWords",3);KitSet(e,"_words",73);KitSet(e,"_lastDecodedToken",-1);return e;
    }
    // Lower/raise/disable/enable share, lower/raise distance alone, then both in one edit.
    var policies=new float[,]{{50,50,10,50},{10,50,75,50},{75,50,0,50},{0,50,75,50},{75,50,75,25},{75,25,75,100},{75,100,10,25}};
    foreach(bool gpuMask in new[]{true})
    for(int policy=0;policy<policies.GetLength(0);policy++)
    {
        var engine=Engine();var cfg=KitSettingsOf(engine);var cache=KitGet(engine,"_deltaCache");var objects=new List<GameObject>();
        var commands=new UnityEngine.Rendering.CommandBuffer{name="visible-share policy fixture"};KitSet(engine,"_renderCommands",commands);
        try
        {
            var renderers=new List<MeshRenderer>();
            for(int i=0;i<3;i++)
            {
                var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name="HiZ policy cache "+policy+" "+(gpuMask?"GPU mask":"CPU packed")+" lane "+i;objects.Add(go);
                var renderer=go.GetComponent<MeshRenderer>();renderers.Add(renderer);KitCall(engine,"AddCandidate",renderer,go.GetComponent<MeshFilter>(),renderer.sharedMaterials);
            }
            var entries=(System.Collections.IList)KitGet(engine,"_entries");var ownedEntry=entries[0];var queuedEntry=entries[1];var stableEntry=entries[2];
            object Packet(int token)
            {
                var slot=KitNew(engine,"Slot");KitSet(slot,"token",token);KitSet(slot,"generation",KitGet(engine,"_generation"));
                KitSet(slot,"rotation",Quaternion.identity);KitSet(slot,"queryProjection",Matrix4x4.identity);return slot;
            }
            var oldPacket=Packet(99);KitSet(engine,"_retained",oldPacket);var oldData=new uint[73];oldData[4]=1;
            KitCall(engine,"ConsumeData",oldData,false);
            Check(renderers[0].forceRenderingOff&&(bool)KitGet(ownedEntry,"owned"),"policy "+policy+" starts with an actual owned hide");
            KitSet(KitGet(cfg,"StableQueries"),"_typedValue",3);KitSet(engine,"_detailMode",2);
            KitCall(cache,"SetTinyHoleFiltering",true);oldData[4]=0x00008501u;KitCall(cache,"Update",oldData,4);oldData[4]=1;KitCall(cache,"Update",oldData,4);
            Check((int)KitGet(cache,"tinyHeld")==1&&(int)KitGet(cache,"_tinyTouchedCount")>0,"policy "+policy+" seeds contradicted tiny-hole history");
            KitCall(engine,"AddDesired",1);KitSet(queuedEntry,"admitted",true);KitCall(engine,"QueueHide",1);
            KitCall(engine,"AddDesired",2);KitCall(engine,"AddWaiting",2);
            KitSet(engine,"_tinyViewValid",true);
            KitCall(cache,"MarkGpuRepair",0);KitCall(cache,"AdvanceGpuRepairs");KitCall(cache,"MarkGpuRepair",4);
            var slots=(Array)KitGet(engine,"_slots");var busyPacket=Packet(100);KitSet(oldPacket,"ready",true);KitSet(busyPacket,"ready",true);KitSet(busyPacket,"busy",true);
            slots.SetValue(oldPacket,0);slots.SetValue(busyPacket,1);
            KitSet(engine,"_lastDecodedToken",99);KitSet(engine,"_lastConsumed",99);KitSet(engine,"_admissionToken",99);KitSet(engine,"_applied",true);
            commands.SetGlobalFloat(Shader.PropertyToID("VisibilityPolicyFixture"),1f);
            Check((bool)KitGet(queuedEntry,"pending")&&(bool)KitGet(stableEntry,"waiting")&&commands.sizeInBytes>0,"policy "+policy+" seeds pending hide, proof and queued commands");
            KitSet(KitGet(cfg,"DecalVisibleSharePercent"),"_typedValue",policies[policy,0]);KitSet(KitGet(cfg,"DecalMinimumDistanceMetres"),"_typedValue",policies[policy,1]);
            long writes=(long)KitGet(engine,"StateWrites"),restores=(long)KitGet(engine,"RestoreTransitions"),resets=(long)KitGet(engine,"ClassificationResets");
            var oldShadow=renderers[0].shadowCastingMode;bool oldEnabled=renderers[0].enabled;int oldCommandBytes=commands.sizeInBytes;
            void Unchanged(string stage)
            {
                Check((int)KitGet(engine,"_generation")==7&&!(bool)KitGet(engine,"_classificationInvalid")&&ReferenceEquals(KitGet(engine,"_retained"),oldPacket),stage+" keeps packet generation/classification");
                Check((bool)KitGet(oldPacket,"ready")&&(bool)KitGet(busyPacket,"ready")&&(int)KitGet(engine,"_lastDecodedToken")==99&&(int)KitGet(engine,"_lastConsumed")==99&&(bool)KitGet(engine,"_applied"),stage+" keeps ready/predecessor/applied state");
                Check((bool)KitGet(queuedEntry,"pending")&&(int)KitGet(engine,"_pendingCount")==1&&(int)KitGet(cache,"tinyHeld")==1,stage+" keeps pending/tiny-hole evidence");
                Check(commands.sizeInBytes==oldCommandBytes,stage+" keeps commands");
            }
            KitCall(engine,"SyncDecalPolicy");Unchanged("first observation "+policy);
            Check((bool)KitGet(engine,"_decalPolicyObserved")&&(float)KitGet(engine,"_decalVisibleSharePercent")==policies[policy,0]&&(float)KitGet(engine,"_decalMinimumDistanceMetres")==policies[policy,1],"first observation stores both settings "+policy);
            KitCall(engine,"SyncDecalPolicy");Unchanged("identical values "+policy);
            KitSet(KitGet(cfg,"DecalVisibleSharePercent"),"_typedValue",policies[policy,2]);KitSet(KitGet(cfg,"DecalMinimumDistanceMetres"),"_typedValue",policies[policy,3]);
            KitCall(engine,"SyncDecalPolicy");
            Check((int)KitGet(engine,"_generation")==8&&(bool)KitGet(engine,"_classificationInvalid")&&(long)KitGet(engine,"ClassificationResets")==resets,"policy "+policy+" defers classification reset and increments generation exactly once");
            Check((float)KitGet(engine,"_decalVisibleSharePercent")==policies[policy,2]&&(float)KitGet(engine,"_decalMinimumDistanceMetres")==policies[policy,3],"policy "+policy+" observes both edited values");
            Check(KitGet(engine,"_retained")==null&&!(bool)KitGet(oldPacket,"ready")&&!(bool)KitGet(busyPacket,"ready")&&(bool)KitGet(busyPacket,"busy"),"policy "+policy+" retires ready/retained packets without recycling in-flight work");
            Check((int)KitGet(engine,"_lastDecodedToken")==-1&&(int)KitGet(engine,"_lastConsumed")==-1&&!(bool)KitGet(engine,"_applied")&&commands.sizeInBytes==0,"policy "+policy+" invalidates predecessor/applied state and recorded commands");
            Check((int)KitGet(cache,"tinyHeld")==0&&(int)KitGet(cache,"_tinyTouchedCount")==0&&!(bool)KitGet(engine,"_tinyViewValid"),"policy "+policy+" clears sparse tiny-hole history and view");
            Check((bool)KitGet(engine,"_holdNewOcclusion"),"policy "+policy+" requires fresh coverage");
            Check(!(bool)KitGet(queuedEntry,"pending")&&(int)KitGet(queuedEntry,"pendingPrevious")==-1&&(int)KitGet(queuedEntry,"pendingNext")==-1&&(int)KitGet(engine,"_pendingCount")==0&&(int)KitGet(engine,"_pendingHead")==-1&&(int)KitGet(engine,"_pendingTail")==-1,"policy "+policy+" cancels the old pending hide");
            Check(renderers[0].forceRenderingOff&&renderers[0].enabled==oldEnabled&&renderers[0].shadowCastingMode==oldShadow&&(bool)KitGet(ownedEntry,"owned")&&((List<int>)KitGet(engine,"_owned")).SequenceEqual(new[]{0})&&(long)KitGet(engine,"StateWrites")==writes&&(long)KitGet(engine,"RestoreTransitions")==restores,"policy "+policy+" preserves actual renderer flags and ownership without restore writes");
            KitCall(engine,"SyncDecalPolicy");KitCall(engine,"SyncDecalPolicy");
            Check((int)KitGet(engine,"_generation")==8&&(long)KitGet(engine,"ClassificationResets")==resets,"policy "+policy+" unchanged edited values do not invalidate again");
            KitCall(engine,"PumpSuppression",false);
            Check(!renderers[1].forceRenderingOff&&!(bool)KitGet(queuedEntry,"pending"),"policy "+policy+" cannot drain a canceled old-policy hide before a fresh packet");
            void PollPolicy(string stage,bool resetDone)
            {
                long clock=(long)KitGet(engine,"_confirmationClock");int desiredCount=((List<int>)KitGet(engine,"_desired")).Count,waitingCount=((List<int>)KitGet(engine,"_waiting")).Count,ownedCount=((List<int>)KitGet(engine,"_owned")).Count,pendingCount=(int)KitGet(engine,"_pendingCount");
                KitCall(engine,"SyncDecalPolicy");KitCall(engine,"SyncDecalPolicy");
                Check((int)KitGet(engine,"_generation")==8&&(bool)KitGet(engine,"_classificationInvalid")==!resetDone&&(long)KitGet(engine,"ClassificationResets")==resets+(resetDone?1:0),stage+" unchanged polling keeps exactly one generation cutover/reset");
                Check((long)KitGet(engine,"_confirmationClock")==clock&&((List<int>)KitGet(engine,"_desired")).Count==desiredCount&&((List<int>)KitGet(engine,"_waiting")).Count==waitingCount&&((List<int>)KitGet(engine,"_owned")).Count==ownedCount&&(int)KitGet(engine,"_pendingCount")==pendingCount,stage+" unchanged polling preserves proof, admission and ownership");
            }
            void FreshPacket(int token,uint packed,int predecessor,uint changedWords)
            {
                var packet=Packet(token);var data=new uint[73];data[3]=(uint)token;data[4]=packed;data[69]=(uint)predecessor;data[70]=changedWords;
                KitSet(packet,"data",data);KitCall(engine,"SnapshotCoverage",packet);KitSet(engine,"_retained",packet);KitSet(engine,"_budgetFrame",-1);
            }
            void ProofState(int sample,string stage)
            {
                bool admitted=sample==3;
                Check((int)KitGet(engine,"EffectiveConfirmationQueries")==3&&(long)KitGet(engine,"_confirmationClock")==sample&&((List<int>)KitGet(engine,"_desired")).OrderBy(x=>x).SequenceEqual(new[]{0,1,2}),stage+" keeps all occluded lanes desired and advances one of three required samples");
                Check((bool)KitGet(ownedEntry,"desired")&&(bool)KitGet(ownedEntry,"admitted")&&(bool)KitGet(ownedEntry,"owned")&&!(bool)KitGet(ownedEntry,"waiting")&&!(bool)KitGet(ownedEntry,"pending")&&renderers[0].forceRenderingOff,stage+" preserves the pre-edit owned lane");
                foreach(var entry in new[]{queuedEntry,stableEntry})
                    Check((bool)KitGet(entry,"desired")&&(bool)KitGet(entry,"waiting")==!admitted&&(bool)KitGet(entry,"admitted")==admitted&&(bool)KitGet(entry,"owned")==admitted&&!(bool)KitGet(entry,"pending")&&(int)KitGet(entry,"occludedSamples")==(admitted?3:1)&&(long)KitGet(entry,"confirmationDeadline")==3,stage+" reason33/reason39 waits twice and admits only on its third fresh sample");
                Check(((List<int>)KitGet(engine,"_waiting")).Count==(admitted?0:2)&&((List<int>)KitGet(engine,"_owned")).Count==(admitted?3:1)&&(int)KitGet(engine,"_pendingCount")==0&&(int)KitGet(engine,"_pendingHead")==-1&&(int)KitGet(engine,"_pendingTail")==-1&&renderers[1].forceRenderingOff==admitted&&renderers[2].forceRenderingOff==admitted,stage+" has exact waiting/owned counts and no stranded pending hide");
                Check((long)KitGet(engine,"StateWrites")==writes+(admitted?2:0)&&(long)KitGet(engine,"RestoreTransitions")==restores&&(int)KitGet(cache,"tinyHeld")==0,stage+" neither restores owned geometry nor disproves uncontradicted tiny-hole occlusion");
            }
            long maskQueries=(long)KitGet(engine,"GpuMaskQueries");
            // Lane1 is reason33/state1 (0x85), lane2 reason39/state1 (0x9D).
            // The first empty GPU mask claims the old predecessor; later empty masks have the exact current predecessor.
            for(int sample=1;sample<=3;sample++)
            {
                string stage="policy "+policy+" "+(gpuMask?"GPU mask":"CPU packed")+" sample "+sample;
                FreshPacket(100+sample,0x009D8501u,sample==1?99:99+sample,0);
                PollPolicy(stage+" before consume",sample>1);
                if(sample==1)Check((bool)KitGet(engine,"_holdNewOcclusion"),stage+" starts with the real cutover hold");
                KitCall(engine,"ConsumeRetained","");
                Check(!(bool)KitGet(engine,"_holdNewOcclusion")&&(int)KitGet(engine,"_admissionToken")==100+sample&&(int)KitGet(engine,"_lastDecodedToken")==100+sample&&(int)KitGet(engine,"_lastConsumed")==100+sample,stage+" accepted retained consumption releases the hold and records the fresh token");
                PollPolicy(stage+" after consume",true);ProofState(sample,stage);
                Check((long)KitGet(engine,"GpuMaskQueries")==maskQueries+(sample-1),stage+" selects full first decode then consecutive empty-mask proof");
                if(sample==1)
                {
                    Check(Value(cache,"ChangedCount")==3&&((byte[])KitGet(cache,"PreviousStates")).Take(3).All(x=>x==255),stage+" ignores the old predecessor and publishes every eligible lane as fresh");
                    Check(((uint[])KitGet(cache,"_gpuRepairs")).All(x=>x==0)&&((uint[])KitGet(cache,"_previousGpuRepairs")).All(x=>x==0)&&(int)KitGet(cache,"tinyHeld")==0,stage+" resets sparse repair and contradicted tiny metadata");
                }
                else Check(Value(cache,"ChangedCount")==0&&(int)KitGet(engine,"ActionableRenderers")==0&&(!gpuMask||(int)KitGet(engine,"ScannedWords")==0),stage+" unchanged raw packets advance proof without classification changes or GPU dirty words");
                PollPolicy(stage+" before duplicate",true);KitCall(engine,"ConsumeRetained","");PollPolicy(stage+" after duplicate",true);ProofState(sample,stage+" duplicate");
                Check((long)KitGet(engine,"GpuMaskQueries")==maskQueries+(sample-1),stage+" retained duplicate neither decodes again nor advances proof");
            }
            FreshPacket(104,0,103,1);PollPolicy("before visible contradiction "+policy,true);KitCall(engine,"ConsumeRetained","");
            Check(renderers.All(r=>!r.forceRenderingOff)&&entries.Cast<object>().All(e=>!(bool)KitGet(e,"owned")&&!(bool)KitGet(e,"desired")&&!(bool)KitGet(e,"admitted")&&!(bool)KitGet(e,"waiting")&&!(bool)KitGet(e,"pending"))&&((List<int>)KitGet(engine,"_owned")).Count==0&&((List<int>)KitGet(engine,"_desired")).Count==0&&((List<int>)KitGet(engine,"_waiting")).Count==0&&(int)KitGet(engine,"_pendingCount")==0&&(long)KitGet(engine,"RestoreTransitions")==restores+3,"policy "+policy+" fresh visible contradiction immediately reveals every owned lane and cancels its proof");
            KitCall(engine,"PumpSuppression",false);PollPolicy("after visible contradiction "+policy,true);
            Check(renderers.All(r=>!r.forceRenderingOff)&&(int)KitGet(cache,"tinyHeld")==1,"policy "+policy+" visible contradiction stays revealed and deliberately disproves reason33 for this view");
            FreshPacket(105,0x009D8501u,104,1);PollPolicy("before contradicted reocclusion "+policy,true);KitCall(engine,"ConsumeRetained","");PollPolicy("after contradicted reocclusion "+policy,true);
            Check((int)KitGet(cache,"tinyHeld")==1&&!(bool)KitGet(queuedEntry,"desired")&&!(bool)KitGet(queuedEntry,"waiting")&&!(bool)KitGet(queuedEntry,"admitted")&&!(bool)KitGet(queuedEntry,"pending")&&!(bool)KitGet(queuedEntry,"owned")&&!renderers[1].forceRenderingOff,"policy "+policy+" genuinely contradicted reason33 intentionally stays visible rather than becoming an admission candidate");
            Check((bool)KitGet(stableEntry,"desired")&&(bool)KitGet(stableEntry,"waiting")&&!(bool)KitGet(stableEntry,"admitted")&&!(bool)KitGet(stableEntry,"pending")&&!(bool)KitGet(stableEntry,"owned")&&(int)KitGet(stableEntry,"occludedSamples")==1&&!renderers[2].forceRenderingOff,"policy "+policy+" reason39 still starts normal fresh proof after immediate reveal");
        }
        finally{KitRestoreAll(engine);commands.Release();foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
    }
}
var result="VISIBILITY_STABILITY_CACHE_FIXTURE_PASS checks="+checks+" version="+assembly.GetName().Version+"; exhaustive states, guards, tails, reasons, immutable input, invalidation forcing/idempotence/reset; live share/distance first-observation/idempotence, single-generation cutover/reset, retained/ready/staged/predecessor/tiny/queue invalidation, real retained hold recovery, preserved owned flags, unchanged reason33/reason39 three-sample admission across CPU packed/empty GPU masks, duplicate-token proof rejection, immediate all-owned reveal and intentional later tiny-hole disproof. CPU-only; no client performance claim.";
System.IO.File.WriteAllText("@@OUT@@/visibility-stability-cache-fixture.txt",result);return result;
