// Matched exact consumers; synthetic packed visibility, no rendering or native writes.
EditorApplication.isPaused=true;
const string root="@@OUT@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var rows=new List<string>{"version,scenario,candidates,samples,decodeMeanMs,decodeP95Ms,scanMeanMs,classificationMeanMs,confirmationMeanMs,rawChangesMean,actionChangesMean,frustumMesh,frustumTree,frustumPane,nativeStateWrites"};
foreach(string version in new[]{"GPU-mask"})
{
    var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
    var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var entry=et.GetNestedType("Entry",BindingFlags.NonPublic);var box=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
    // Pre-migration probe: five entries pinned, every other entry null so the engine's absent-entry fallback applied. The fallbacks are gone, so each one is pinned
    // here to its former constant (SettingDefaults-backed fallbacks already equal the shipped default).
    var settings=KitSettings(a,("KeepShadows",true),("StableQueries",18),("CoverJitterCycle",false),("HideBudget",256),("MaxExternalStatusChecksPerFrame",0),
        ("StaticBoundsPadding",-1f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("DetailPolicy","Conservative"),("DetailDistance",100f),("DetailDiameter",2f),("DetailVisibleArea",4f),("HeldGlimpseArea",8f),
        ("PreservedShadowMinDiameter",0f),("IgnoreActors",false),("NearIgnoreDepth",0f),("NearIgnoreWidth",0f),("NearIgnoreHeight",0f),("OffscreenBehindHides",false),("StabilizeTinyHoles",true),
        ("DecalVisibleSharePercent",0f),("NearZoneSidePadding",15f),("NearZoneBandBelow",2f),("NearZoneBandAbove",1f),("StartupHideWarmupSeconds",0f),("DisableHiddenLodGroups",false));
    var host=KitHost(a,null,0);
    // Pre-migration engine: uninitialized, only the fields below set; no KitEngine init, gate, or hook binding.
    const int n=405037,changed=90000;
    var engine=KitEmpty(et);
    KitSet(engine,"_host",host);KitSet(engine,"_settings",settings);KitSet(engine,"_pendingHead",-1);KitSet(engine,"_pendingTail",-1);KitSet(engine,"_budgetFrame",-1);KitSet(engine,"_generation",1);KitSet(engine,"_admissionToken",-1);
    var entries=(System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entry));entries.GetType().GetProperty("Capacity").SetValue(entries,n);
    var boxes=Array.CreateInstance(box,n);var valid=Activator.CreateInstance(box);KitSet(valid,"valid",1u);var owned=new List<int>(n);var suppressed=new int[3];
    for(int i=0;i<n;i++){var e=Activator.CreateInstance(entry,true);KitSet(e,"owned",true);KitSet(e,"ownedIndex",i);KitSet(e,"kind",(byte)(i%3));entries.Add(e);boxes.SetValue(valid,i);owned.Add(i);suppressed[i%3]++;}
    KitSet(engine,"_entries",entries);KitSet(engine,"_boxes",boxes);KitSet(engine,"_owned",owned);
    foreach(string name in new[]{"_desired","_retry","_waiting"})KitSet(engine,name,new List<int>(n));
    foreach(string name in new[]{"InFrustum","AlreadyDisabled"})KitSet(engine,name,new int[3]);KitSet(engine,"Suppressed",suppressed);KitSet(engine,"_applyQueue",new int[n]);
    KitSet(engine,"_deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,new object[]{n},null));
    var slot=Activator.CreateInstance(slotType,true);KitSet(slot,"queryProjection",Matrix4x4.identity);KitSet(engine,"_retained",slot);
    int compact=4+(n+3)/4,masks=(compact-4+31)/32;bool gpu=true;KitSet(engine,"_compactWords",compact);KitSet(engine,"_dirtyMaskWords",masks);KitSet(engine,"_words",compact+1+masks);KitSet(engine,"_lastDecodedToken",-1);var data=new uint[compact+1+masks];for(int i=4;i<compact;i++)data[i]=0x01010101u;
    int token=0;
    foreach(string scenario in new[]{"unchanged-owned","owned-frustum-90k"})
    {
        var samples=new List<double>();double scans=0,classes=0,confirms=0,raw=0,actions=0;
        for(int i=0;i<96;i++)
        {
            uint packed=scenario=="unchanged-owned"||i%2==0?0x01010101u:0x03030303u;for(int w=4;w<4+changed/4;w++)data[w]=packed;
            if(gpu){data[compact]=(uint)token;for(int m=0;m<masks;m++){int left=changed/4-m*32;data[compact+1+m]=scenario=="unchanged-owned"?0u:left>=32?uint.MaxValue:left<=0?0u:(1u<<left)-1;}}
            KitSet(slot,"token",++token);KitSet(engine,"_budgetFrame",-1);KitConsume(engine,data,false);
            if(i>=32){samples.Add(KitTimingMs(engine,"DecodeMs"));scans+=KitTimingMs(engine,"PackedScanMs");classes+=KitTimingMs(engine,"ClassificationMs");confirms+=KitTimingMs(engine,"ConfirmationMs");raw+=KitTimingMs(engine,"ChangedRenderers");actions+=KitTimingMs(engine,"ActionableRenderers");}
        }
        if(KitStat(engine,"StateWrites")!=0||owned.Count!=n)throw new Exception("Probe changed native/held visibility");
        var frustum=KitInFrustum(engine);int expected=scenario=="unchanged-owned"?n:n-changed;
        if(frustum.Sum()!=expected)throw new Exception("Frustum aggregation mismatch "+version+" "+scenario);
        samples.Sort();string N(double v)=>v.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
        rows.Add(string.Join(",",version,scenario,n,samples.Count,N(samples.Average()),N(samples[(int)((samples.Count-1)*.95)]),N(scans/samples.Count),N(classes/samples.Count),N(confirms/samples.Count),N(raw/samples.Count),N(actions/samples.Count),frustum[0],frustum[1],frustum[2],KitStat(engine,"StateWrites")));
    }
}
System.IO.File.WriteAllLines(root+"/gpu-option-cpu-probe.csv",rows);return string.Join("\n",rows)+"\nExact built CPU consumers, synthetic405037 held candidates, matched frustum counts and zero native writes. No live/GPU/frame performance claim.";
