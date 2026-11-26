// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var modPaths=a.GetType("FuckThisCulling.ModPaths",true);
// Each explicit refresh models a fresh game frame; shared-frame budgets have a separate fixture.
object Call(object o,string n,params object[] args){if(n=="RefreshCoverage"){KitSetAny(o,"_coverageFrame",-1);return KitCallAny(o,n,args);}return KitCall(o,n,args);}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the registry and consumer read.
    var settings=KitSettings(a,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("PreservedShadowRadius",0f),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("StaticBoundsPadding",-1f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("PreservedShadowMinDiameter",0f));
    KitSet(modPaths,"_pluginDir","@@OUT@@/coverage-trace-fixture");
    return KitEngine(a,capacity,settings,KitHost(a,null,"D"),null);
}
var engine=Engine(16);int token=0;
int EntryCount()=>(int)KitGet(KitRegistry(engine),"Count");
// Coverage policy of the slot's current registry facts (SlotLifecycle.CoverageEligible takes the facts, not the slot).
bool CoverageEligible(int index)=>(bool)KitCall(KitLifecycle(engine),"CoverageEligible",KitCall(KitRegistry(engine),"CoverageFacts",index));
int Add(GameObject go){var r=go.GetComponent<MeshRenderer>();KitCallAny(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);return KitSlotOf(engine,r);}
object Slot(int index,int version){var s=KitNewQuerySlot(engine);KitSet(s,"token",++token);var versions=new int[16];versions[index]=version;KitSetPacketVersions(engine,s,versions);var data=new uint[8];data[4+index/4]=1u<<((index&3)*8);KitSet(s,"data",data);return s;}
void Consume(object slot){KitSet(engine,"_retained",slot);KitValidateCoverageResult(engine,slot);KitConsume(engine,(uint[])KitGet(slot,"data"),false);}
// No engine method claims a renderer without proof traffic, so MarkOwned seeds the ledger through the engine's private writer, in the order the former entry writes ran.
void MarkOwned(int index,MeshRenderer r)
{
    var writer=KitLedgerWriter(engine);
    KitCall(writer,"CaptureBaseline",index,UnityEngine.Rendering.ShadowCastingMode.Off);KitCall(writer,"SetAppliedShadow",index,UnityEngine.Rendering.ShadowCastingMode.Off);r.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;r.forceRenderingOff=true;
    KitCall(writer,"SetOwned",index,true);KitCall(writer,"AddOwned",index);KitCall(writer,"IncrementSuppressed",KitKind(engine,index));
}
// QueryBoxes keeps its box policy in one immutable captured struct: patch one value in a copy and store it back, leaving the captured flag as it was.
void Cover(string name,object value){var boxes=KitBoxes(engine);var coverage=KitGet(boxes,"_coverage");KitSet(coverage,name,value);KitSet(boxes,"_coverage",coverage);}
var useRoot=modPaths.GetMethod("UseRoot",BindingFlags.Static|BindingFlags.NonPublic);useRoot.Invoke(null,new object[]{"@@OUT@@/coverage-trace-fixture"});
try
{
    var go=Cube("HiZ geometry moving cube");var renderer=go.GetComponent<MeshRenderer>();var e=Add(go);int version=KitVersion(engine,0);
    Check((bool)KitCall(KitRegistry(engine),"IsDynamic",0),"late renderer is registered with versioned bounds");Consume(Slot(0,version));Check(KitOwned(engine,e)&&renderer.forceRenderingOff,"current matching proof hides");
    go.transform.position=new Vector3(.25f,0,0);Call(engine,"RefreshCoverage");Check(KitOwned(engine,e)&&KitVersion(engine,0)==version,"movement inside the tested padded volume retains valid proof");
    var old=Slot(0,version);go.transform.position=new Vector3(3,2,1);Call(engine,"RefreshCoverage");
    Check(!KitOwned(engine,e)&&!renderer.forceRenderingOff&&KitVersion(engine,0)>version,"movement restores and revokes proof");Consume(old);Check(!KitOwned(engine,e)&&(((uint[])KitGet(old,"data"))[4]&3)==2,"old transform proof becomes uncertain");
    Consume(Slot(0,KitVersion(engine,0)));Check(KitOwned(engine,e),"settled new transform can be hidden after fresh proof");
    old=Slot(0,KitVersion(engine,0));replacement=Object.Instantiate(go.GetComponent<MeshFilter>().sharedMesh);go.GetComponent<MeshFilter>().sharedMesh=replacement;Call(engine,"RefreshCoverage");
    Check(!KitOwned(engine,e)&&!renderer.forceRenderingOff,"mesh replacement releases owned suppression");Consume(old);Check(!KitOwned(engine,e),"old mesh proof cannot hide replacement");
    Call(KitLifecycle(engine),"Retire",0);int retiredVersion=KitVersion(engine,0);int dirtyBefore=((List<int>)KitGet(KitBoxes(engine),"_dirty")).Count;
    var reused=Cube("HiZ geometry reused slot");var reusedRenderer=reused.GetComponent<MeshRenderer>();var newEntry=Add(reused);
    Check(EntryCount()==1&&KitVersion(engine,0)>retiredVersion,"reused index has a new incarnation");Check(((List<int>)KitGet(KitBoxes(engine),"_dirty")).Count==dirtyBefore,"reuse does not duplicate dirty upload indices");
    Consume(old);Check(!KitOwned(engine,newEntry)&&!reusedRenderer.forceRenderingOff,"old incarnation cannot affect reused index");
    Consume(Slot(0,KitVersion(engine,0)));Check(KitOwned(engine,newEntry),"new incarnation can acquire current proof");
    var windowObject=new GameObject("HiZ geometry ordinary window");objects.Add(windowObject);windowObject.SetActive(false);var window=windowObject.AddComponent<EFT.Interactive.WindowBreaker>();window.Renderer=reusedRenderer;reused.transform.SetParent(windowObject.transform,true);Call(engine,"RefreshCoverage");
    Check(!KitOwned(engine,newEntry)&&!reusedRenderer.forceRenderingOff,"inactive/reparented window association restores old ownership");Check(KitKind(engine,0)==2&&(EFT.Interactive.WindowBreaker)KitCall(KitRegistry(engine),"Window",0)==window,"owner adoption reclassifies window");
    KitSet(KitLifecycle(engine),"_eligibility._nativeGlassActive",false);Check(CoverageEligible(0),"ordinary intact window is eligible");window.FirstHitPosition=new Vector3(1,2,3);Check(!CoverageEligible(0),"damaged original window is excluded");window.FirstHitPosition=null;
    KitSet(KitLifecycle(engine),"_eligibility._nativeGlassActive",true);Check(!CoverageEligible(0),"native procedural manager bypass");KitSet(KitLifecycle(engine),"_eligibility._nativeGlassActive",false);
    // A second pane under the same breaker is not WindowBreaker.Renderer; it must still be culled and restored by the owner.
    var siblingPane=Cube("HiZ geometry sibling pane");siblingPane.transform.SetParent(windowObject.transform,true);window.Renderer=siblingPane.GetComponent<MeshRenderer>();
    Check(CoverageEligible(0),"second pane of an intact window is eligible");window.FirstHitPosition=new Vector3(1,2,3);Check(!CoverageEligible(0),"second pane of a damaged window is excluded");window.FirstHitPosition=null;
    MarkOwned(newEntry,reusedRenderer);KitCallAny(engine,"BeforeOwnerMutation",window,false);Check(!reusedRenderer.forceRenderingOff&&!KitOwned(engine,newEntry),"pre-break mutation restores flags of every pane before native work");
    window.Renderer=reusedRenderer;
    MarkOwned(newEntry,reusedRenderer);KitCallAny(engine,"BeforeOwnerMutation",window,false);Check(!reusedRenderer.forceRenderingOff&&!KitOwned(engine,newEntry),"pre-break mutation restores flags before native work");
    var lootObject=new GameObject("HiZ geometry pooled loot");objects.Add(lootObject);lootObject.SetActive(false);var loot=lootObject.AddComponent<EFT.Interactive.LootItem>();var lootMesh=Cube("HiZ geometry loot mesh");lootMesh.transform.SetParent(lootObject.transform,false);var lootEntry=Add(lootMesh);var lootRenderer=lootMesh.GetComponent<MeshRenderer>();int lootIndex=KitSlotOf(engine,lootRenderer);MarkOwned(lootIndex,lootRenderer);
    KitCallAny(engine,"BeforeOwnerMutation",loot,true);Check(!lootRenderer.forceRenderingOff&&KitRetired(engine,lootIndex),"pool return restores and retires old loot incarnation");
    KitCallAny(engine,"AfterOwnerMutation",loot,false);Check(!((HashSet<Component>)KitGet(KitRegistry(engine),"_queuedOwners")).Contains(loot),"nested pool callbacks cannot revive retired loot");KitCallAny(engine,"AfterOwnerMutation",loot,true);Check(!((HashSet<Component>)KitGet(KitRegistry(engine),"_retiredOwners")).Contains(loot),"new Init reopens owner incarnation");
    Call(engine,"RefreshCoverage");Check(((HashSet<Component>)KitGet(KitRegistry(engine),"_queuedOwners")).Contains(loot),"inactive freshly initialized loot remains queued for activation");
    // A queued candidate not visited by the background budget must still have
    // its current geometry checked before a future frame can hide it.
    var delayedObject=Cube("HiZ delayed dynamic candidate");var delayedEntry=Add(delayedObject);var delayedRenderer=delayedObject.GetComponent<MeshRenderer>();int delayedIndex=KitSlotOf(engine,delayedRenderer);
    var cfg=KitSettingsOf(engine);KitSet(KitGet(cfg,"HideBudget"),"_typedValue",0);Consume(Slot(delayedIndex,KitVersion(engine,delayedIndex)));Check(KitWaiting(engine,delayedIndex)&&!delayedRenderer.forceRenderingOff,"dynamic hide can wait for budgeted admission");
    delayedObject.transform.position=new Vector3(50,0,0);KitNewFrame(engine);KitSet(KitGet(cfg,"HideBudget"),"_typedValue",256);KitPump(engine,false);
    Check(!delayedRenderer.forceRenderingOff&&!KitPending(engine,delayedIndex)&&!KitAdmitted(engine,delayedIndex),"queued hide checks moved geometry even outside background refresh budget");
    Consume(Slot(delayedIndex,KitVersion(engine,delayedIndex)));Check(delayedRenderer.forceRenderingOff,"fresh proof at new position can hide afterward");Call(engine,"RestoreAll");
    // Diagnostic storage must cover reserve slots, and index reuse must not
    // silently attach old events to the replacement renderer's name.
    Call(engine,"StartTrace","fixture-"+Guid.NewGuid().ToString("N"),8);var traceSlot=Slot(delayedIndex,KitVersion(engine,delayedIndex));KitSet(engine,"_retained",traceSlot);KitCallAny(engine,"TraceFrameBegin",traceSlot);KitCallAny(engine,"TraceClassification",delayedIndex,(byte)0);KitCallAny(engine,"TraceClassification",delayedIndex,(byte)1);
    var trace=KitGetAny(engine,"_trace");Check(((byte[])KitGet(trace,"_previous")).Length==16,"trace includes late membership reserve");
    Call(KitLifecycle(engine),"Retire",delayedIndex);var replacementObject=Cube("HiZ trace replacement");var replacementEntry=Add(replacementObject);int replacementIndex=KitSlotOf(engine,replacementObject.GetComponent<MeshRenderer>());Check(replacementIndex==delayedIndex,"trace test reuses the same numeric slot");KitCallAny(engine,"TraceClassification",replacementIndex,(byte)0);KitCallAny(engine,"TraceClassification",replacementIndex,(byte)1);
    Check(((string)Call(engine,"ExportTrace")).Contains("identityChangedSlots=1"),"trace reports renderer identity reuse");
    Cover("SmallDistanceEnabled",true);Cover("SmallDiameter",.2f);var tiny=Cube("HiZ physically tiny candidate");tiny.transform.localScale=Vector3.one*.05f;Add(tiny);int tinyIndex=KitSlotOf(engine,tiny.GetComponent<MeshRenderer>());var tinyBox=KitBox(engine,tinyIndex);
    Check(((uint)KitGet(tinyBox,"tag")&256u)!=0&&((Vector3)KitGet(tinyBox,"extent")).magnitude>.2f,"small-object tag uses unpadded physical bounds");Cover("SmallDistanceEnabled",false);
    var ancestor=new GameObject("HiZ ancestor adoption fixture");objects.Add(ancestor);var middle=new GameObject("HiZ unchanged immediate parent");objects.Add(middle);middle.transform.SetParent(ancestor.transform,false);var adopted=Cube("HiZ player adoption mesh");adopted.transform.SetParent(middle.transform,false);var adoptedEntry=Add(adopted);var adoptedRenderer=adopted.GetComponent<MeshRenderer>();int adoptedIndex=KitSlotOf(engine,adoptedRenderer);Consume(Slot(adoptedIndex,KitVersion(engine,adoptedIndex)));
    var playerRoot=new GameObject("HiZ inactive player ancestry fixture");objects.Add(playerRoot);playerRoot.SetActive(false);playerRoot.AddComponent<EFT.Player>();var oldMatrix=adoptedRenderer.localToWorldMatrix;var oldParent=adopted.transform.parent;var oldAnchorParent=(Transform)KitCall(KitRegistry(engine),"AnchorParent",adoptedIndex);ancestor.transform.SetParent(playerRoot.transform,true);
    Check(adoptedRenderer.localToWorldMatrix==oldMatrix&&adopted.transform.parent==oldParent&&((Transform)KitCall(KitRegistry(engine),"Anchor",adoptedIndex)).parent==oldAnchorParent,"ancestor adoption can preserve immediate parents and world matrix");
    Check((bool)Call(KitGet(KitLifecycle(engine),"_refresh"),"RejectPlayerAncestry",adoptedIndex)&&!adoptedRenderer.forceRenderingOff&&!KitOwned(engine,adoptedIndex),"direct ancestry gate releases held renderer beneath a player");
    ancestor.transform.SetParent(null,true);KitSetAny(engine,"_coverageFrame",-1);Call(engine,"RefreshCoverage");Check(!(bool)KitCall(KitRegistry(engine),"AttachedToPlayer",adoptedIndex),"detached dynamic object can regain coverage");
    for(int i=0;i<18;i++)Add(Cube("HiZ bounded capacity "+i));Check((long)KitGetAny(engine,"DynamicCapacityDrops")>0&&EntryCount()==16,"capacity exhaustion stays bounded and leaves new objects visible");
    foreach(var item in objects.Where(o=>o!=null&&o.name.StartsWith("HiZ bounded capacity")))Check(!item.GetComponent<MeshRenderer>().forceRenderingOff,"overflow path does not claim renderer flags");
    Call(engine,"RestoreAll");Check(KitOwnedCount(engine)==0,"all fixture ownership released");
    var result="COVERAGE_GEOMETRY_FIXTURE_PASS checks="+checks+"; movement, mesh replacement, incarnation reuse, dirty uploads, owner adoption, windows, pre-mutation/pool restoration, deferred activation and capacity fail-open. CPU-only; no live coverage/performance acceptance.";
    System.IO.File.WriteAllText("@@OUT@@/coverage-geometry-fixture-"+a.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{useRoot.Invoke(null,new object[]{null});KitSet(modPaths,"_pluginDir",null);Call(engine,"RestoreAll");foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);if(replacement!=null)Object.DestroyImmediate(replacement);}
