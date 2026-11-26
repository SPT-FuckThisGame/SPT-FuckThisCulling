// Matched exact consumers; synthetic packed visibility, no rendering or native writes.
EditorApplication.isPaused=true;
const string root="@@OUT@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var rows=new List<string>{"version,scenario,candidates,samples,decodeMeanMs,decodeP95Ms,scanMeanMs,classificationMeanMs,confirmationMeanMs,rawChangesMean,actionChangesMean,frustumMesh,frustumTree,frustumPane,nativeStateWrites"};
foreach(string version in new[]{"GPU-mask"})
{
    var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
    var box=KitBoxType(a);
    // Pre-migration probe: five entries pinned, every other entry null so the engine's absent-entry fallback applied. The fallbacks are gone, so each one is pinned
    // here to its former constant (SettingDefaults-backed fallbacks already equal the shipped default).
    var settings=KitSettings(a,("PreservedShadowRadius",1e9f),("StableQueries",18),("CoverJitterCycle",false),("HideBudget",256),("MaxExternalStatusChecksPerFrame",0),
        ("StaticBoundsPadding",-1f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("DetailPolicy","Conservative"),("DetailDistance",100f),("DetailDiameter",2f),("DetailVisibleArea",4f),("HeldGlimpseArea",8f),
        ("PreservedShadowMinDiameter",0f),("IgnoreActors",false),("NearIgnoreDepth",0f),("NearIgnoreWidth",0f),("NearIgnoreHeight",0f),("OffscreenBehindHides",false),("StabilizeTinyHoles",true),
        ("DecalVisibleSharePercent",0f),("NearZoneSidePadding",15f),("NearZoneBandBelow",2f),("NearZoneBandAbove",1f),("StartupHideWarmupSeconds",0f),("DisableHiddenLodGroups",false));
    var host=KitHost(a,null,0);
    // The kit builds the engine through its production constructor; the probe keeps its former shape: a closed registry (Stage appends bare candidates), no gate in any holder, no held-mask words
    // (HeldMask.Sync returns early) and the disabled-LOD controller still in its preparing topology phase.
    const int n=405037,changed=90000;
    var engine=KitEngine(a,n,settings,host,null);
    KitUseGate(engine,null);KitSet(KitRegistry(engine),"_open",false);KitSet(KitHeldMask(engine),"_bits",null);KitSet(KitDisabledLods(engine),"_topologyPreparing",true);
    // Slot identity and query boxes live in the engine's EngineCore: each lane is a bare staged registry candidate (kind i%3, no renderer) with a valid box. KitEngine sealed the per-slot arrays at n.
    // Reflection is resolved once, outside the 405,037-lane loop.
    var core=KitGet(engine,"_core");
    // The frame stamp and the admission token live in the scheduler and the confirmation policy of the core.
    var scheduler=KitScheduler(engine);KitSet(scheduler,"_budgetFrame",-1);KitSet(KitConfirmation(engine),"_admissionToken",-1);
    var registry=KitGet(core,"Registry");var queryBoxes=KitGet(core,"Boxes");
    var candidateType=registry.GetType().GetNestedType("Candidate",KitNested)??throw new MissingMemberException(registry.GetType().FullName,"Candidate");
    var stage=registry.GetType().GetMethod("Stage",KitInstance)??throw new MissingMethodException(registry.GetType().FullName,"Stage");
    var setKind=candidateType.GetProperty("Kind",KitInstance).GetSetMethod(true);var setBox=queryBoxes.GetType().GetMethod("Set",KitInstance)??throw new MissingMethodException(queryBoxes.GetType().FullName,"Set");
    var valid=Activator.CreateInstance(box);KitSet(valid,"valid",1u);
    // No engine method claims 405,037 renderers without proof traffic, so the lanes are seeded through the ledger writer private to RendererSuppression (methods resolved once, outside the loop).
    var writer=KitLedgerWriter(engine);var writerType=writer.GetType();
    var setOwned=writerType.GetMethod("SetOwned",KitAll)??throw new MissingMethodException(writerType.FullName,"SetOwned");var addOwned=writerType.GetMethod("AddOwned",KitAll)??throw new MissingMethodException(writerType.FullName,"AddOwned");var incrementSuppressed=writerType.GetMethod("IncrementSuppressed",KitAll)??throw new MissingMethodException(writerType.FullName,"IncrementSuppressed");
    for(int i=0;i<n;i++){var candidate=KitEmpty(candidateType);setKind.Invoke(candidate,new object[]{(byte)(i%3)});stage.Invoke(registry,new object[]{candidate});setBox.Invoke(queryBoxes,new object[]{i,valid});setOwned.Invoke(writer,new object[]{i,true});addOwned.Invoke(writer,new object[]{i});incrementSuppressed.Invoke(writer,new object[]{i%3});}
    // Desired/waiting membership, the in-frustum counts, the pending/retry hide queue (HideQueue, AlreadyDisabledCount) and the consumer's apply queue live in the EngineCore, sized by Seal(n) above.
    KitSetDeltaCache(engine,Activator.CreateInstance(a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,new object[]{n},null));
    var slot=KitNewQuerySlot(engine);KitSet(slot,"queryProjection",Matrix4x4.identity);KitSet(engine,"_retained",slot);
    int compact=4+(n+3)/4,masks=(compact-4+31)/32;bool gpu=true;KitSet(KitPipeline(engine),"_compactWords",compact);KitSet(KitPipeline(engine),"_dirtyMaskWords",masks);KitSet(KitPipeline(engine),"_words",compact+1+masks);KitSet(KitDecoder(engine),"_lastDecodedToken",-1);var data=new uint[compact+1+masks];for(int i=4;i<compact;i++)data[i]=0x01010101u;
    int token=0;
    foreach(string scenario in new[]{"unchanged-owned","owned-frustum-90k"})
    {
        var samples=new List<double>();double scans=0,classes=0,confirms=0,raw=0,actions=0;
        for(int i=0;i<96;i++)
        {
            uint packed=scenario=="unchanged-owned"||i%2==0?0x01010101u:0x03030303u;for(int w=4;w<4+changed/4;w++)data[w]=packed;
            if(gpu){data[compact]=(uint)token;for(int m=0;m<masks;m++){int left=changed/4-m*32;data[compact+1+m]=scenario=="unchanged-owned"?0u:left>=32?uint.MaxValue:left<=0?0u:(1u<<left)-1;}}
            KitSet(slot,"token",++token);KitSet(scheduler,"_budgetFrame",-1);KitConsume(engine,data,false);
            if(i>=32){samples.Add(KitTimingMs(KitOwner(engine,"DecodeMs"),"DecodeMs"));scans+=KitTimingMs(KitOwner(engine,"PackedScanMs"),"PackedScanMs");classes+=KitTimingMs(KitOwner(engine,"ClassificationMs"),"ClassificationMs");confirms+=KitTimingMs(KitOwner(engine,"ConfirmationMs"),"ConfirmationMs");raw+=KitTimingMs(KitOwner(engine,"ChangedRenderers"),"ChangedRenderers");actions+=KitTimingMs(KitOwner(engine,"ActionableRenderers"),"ActionableRenderers");}
        }
        if(KitStat(KitOwner(engine,"StateWrites"),"StateWrites")!=0||KitOwnedCount(engine)!=n)throw new Exception("Probe changed native/held visibility");
        var frustum=KitInFrustum(engine);int expected=scenario=="unchanged-owned"?n:n-changed;
        if(frustum.Sum()!=expected)throw new Exception("Frustum aggregation mismatch "+version+" "+scenario);
        samples.Sort();string N(double v)=>v.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
        rows.Add(string.Join(",",version,scenario,n,samples.Count,N(samples.Average()),N(samples[(int)((samples.Count-1)*.95)]),N(scans/samples.Count),N(classes/samples.Count),N(confirms/samples.Count),N(raw/samples.Count),N(actions/samples.Count),frustum[0],frustum[1],frustum[2],KitStat(KitOwner(engine,"StateWrites"),"StateWrites")));
    }
}
System.IO.File.WriteAllLines(root+"/gpu-option-cpu-probe.csv",rows);return string.Join("\n",rows)+"\nExact built CPU consumers, synthetic405037 held candidates, matched frustum counts and zero native writes. No live/GPU/frame performance claim.";
