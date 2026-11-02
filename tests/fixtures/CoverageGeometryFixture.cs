// CPU-only registry/version/lifecycle checks with ordinary Unity renderers.
// No camera renders, shader dispatches, scene stepping or game loot initialization.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var modPaths=a.GetType("FuckThisCulling.ModPaths",true);
// Each explicit refresh models a fresh game frame; shared-frame budgets have a separate fixture.
object Call(object o,string n,params object[] args){if(n=="RefreshCoverage")KitSet(o,"_coverageFrame",-1);return KitCall(o,n,args);}
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Coverage geometry fixture: "+why);}
var objects=new List<GameObject>();Mesh replacement=null;
GameObject Cube(string name){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=name;objects.Add(go);return go;}
object Engine(int capacity)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones the registry and consumer read.
    var settings=KitSettings(a,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("KeepShadows",false),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("DecalVisibleSharePercent",0f),("StaticBoundsPadding",-1f),("OrientedBounds",false),("DepthBiasMaxMetres",0f),("PreservedShadowMinDiameter",0f));
    KitSet(modPaths,"_pluginDir","@@OUT@@/coverage-trace-fixture");
    return KitEngine(a,capacity,settings,KitHost(a,null,"D"),null);
}
var engine=Engine(16);var entries=(System.Collections.IList)KitGet(engine,"_entries");int token=0;
object Add(GameObject go){var r=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);return ((Dictionary<MeshRenderer,int>)KitGet(engine,"_rendererIndex")).TryGetValue(r,out int index)?entries[index]:null;}
object Slot(int index,int version){var s=KitNew(engine,"Slot");KitSet(s,"token",++token);var versions=new int[16];versions[index]=version;KitSet(s,"entryVersions",versions);var data=new uint[8];data[4+index/4]=1u<<((index&3)*8);KitSet(s,"data",data);return s;}
void Consume(object slot){KitSet(engine,"_retained",slot);Call(engine,"ValidateCoverageResult",slot);Call(engine,"ConsumeData",(uint[])KitGet(slot,"data"),false);}
void MarkOwned(object entry,int index,MeshRenderer r)
{
    KitSet(entry,"oldForce",false);KitSet(entry,"oldShadow",UnityEngine.Rendering.ShadowCastingMode.Off);KitSet(entry,"appliedShadow",UnityEngine.Rendering.ShadowCastingMode.Off);r.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;r.forceRenderingOff=true;
    var owned=(List<int>)KitGet(engine,"_owned");KitSet(entry,"owned",true);KitSet(entry,"ownedIndex",owned.Count);owned.Add(index);((int[])KitGet(engine,"Suppressed"))[(byte)KitGet(entry,"kind")]++;
}
var useRoot=modPaths.GetMethod("UseRoot",BindingFlags.Static|BindingFlags.NonPublic);useRoot.Invoke(null,new object[]{"@@OUT@@/coverage-trace-fixture"});
try
{
    var go=Cube("HiZ geometry moving cube");var renderer=go.GetComponent<MeshRenderer>();var e=Add(go);int version=(int)KitGet(e,"version");
    Check((bool)KitGet(e,"dynamic"),"late renderer is registered with versioned bounds");Consume(Slot(0,version));Check((bool)KitGet(e,"owned")&&renderer.forceRenderingOff,"current matching proof hides");
    go.transform.position=new Vector3(.25f,0,0);Call(engine,"RefreshCoverage");Check((bool)KitGet(e,"owned")&&(int)KitGet(e,"version")==version,"movement inside the tested padded volume retains valid proof");
    var old=Slot(0,version);go.transform.position=new Vector3(3,2,1);Call(engine,"RefreshCoverage");
    Check(!(bool)KitGet(e,"owned")&&!renderer.forceRenderingOff&&(int)KitGet(e,"version")>version,"movement restores and revokes proof");Consume(old);Check(!(bool)KitGet(e,"owned")&&(((uint[])KitGet(old,"data"))[4]&3)==2,"old transform proof becomes uncertain");
    Consume(Slot(0,(int)KitGet(e,"version")));Check((bool)KitGet(e,"owned"),"settled new transform can be hidden after fresh proof");
    old=Slot(0,(int)KitGet(e,"version"));replacement=Object.Instantiate(go.GetComponent<MeshFilter>().sharedMesh);go.GetComponent<MeshFilter>().sharedMesh=replacement;Call(engine,"RefreshCoverage");
    Check(!(bool)KitGet(e,"owned")&&!renderer.forceRenderingOff,"mesh replacement releases owned suppression");Consume(old);Check(!(bool)KitGet(e,"owned"),"old mesh proof cannot hide replacement");
    Call(engine,"RetireEntry",0);int retiredVersion=(int)KitGet(e,"version");int dirtyBefore=((List<int>)KitGet(engine,"_dirtyBounds")).Count;
    var reused=Cube("HiZ geometry reused slot");var reusedRenderer=reused.GetComponent<MeshRenderer>();var newEntry=Add(reused);
    Check(entries.Count==1&&(int)KitGet(newEntry,"version")>retiredVersion,"reused index has a new incarnation");Check(((List<int>)KitGet(engine,"_dirtyBounds")).Count==dirtyBefore,"reuse does not duplicate dirty upload indices");
    Consume(old);Check(!(bool)KitGet(newEntry,"owned")&&!reusedRenderer.forceRenderingOff,"old incarnation cannot affect reused index");
    Consume(Slot(0,(int)KitGet(newEntry,"version")));Check((bool)KitGet(newEntry,"owned"),"new incarnation can acquire current proof");
    var windowObject=new GameObject("HiZ geometry ordinary window");objects.Add(windowObject);windowObject.SetActive(false);var window=windowObject.AddComponent<EFT.Interactive.WindowBreaker>();window.Renderer=reusedRenderer;reused.transform.SetParent(windowObject.transform,true);Call(engine,"RefreshCoverage");
    Check(!(bool)KitGet(newEntry,"owned")&&!reusedRenderer.forceRenderingOff,"inactive/reparented window association restores old ownership");Check((byte)KitGet(newEntry,"kind")==2&&(EFT.Interactive.WindowBreaker)KitGet(newEntry,"window")==window,"owner adoption reclassifies window");
    KitSet(engine,"_nativeGlassActive",false);Check((bool)Call(engine,"CoverageEligible",newEntry),"ordinary intact window is eligible");window.FirstHitPosition=new Vector3(1,2,3);Check(!(bool)Call(engine,"CoverageEligible",newEntry),"damaged original window is excluded");window.FirstHitPosition=null;
    KitSet(engine,"_nativeGlassActive",true);Check(!(bool)Call(engine,"CoverageEligible",newEntry),"native procedural manager bypass");KitSet(engine,"_nativeGlassActive",false);
    // A second pane under the same breaker is not WindowBreaker.Renderer; it must still be culled and restored by the owner.
    var siblingPane=Cube("HiZ geometry sibling pane");siblingPane.transform.SetParent(windowObject.transform,true);window.Renderer=siblingPane.GetComponent<MeshRenderer>();
    Check((bool)Call(engine,"CoverageEligible",newEntry),"second pane of an intact window is eligible");window.FirstHitPosition=new Vector3(1,2,3);Check(!(bool)Call(engine,"CoverageEligible",newEntry),"second pane of a damaged window is excluded");window.FirstHitPosition=null;
    MarkOwned(newEntry,0,reusedRenderer);Call(engine,"BeforeOwnerMutation",window,false);Check(!reusedRenderer.forceRenderingOff&&!(bool)KitGet(newEntry,"owned"),"pre-break mutation restores flags of every pane before native work");
    window.Renderer=reusedRenderer;
    MarkOwned(newEntry,0,reusedRenderer);Call(engine,"BeforeOwnerMutation",window,false);Check(!reusedRenderer.forceRenderingOff&&!(bool)KitGet(newEntry,"owned"),"pre-break mutation restores flags before native work");
    var lootObject=new GameObject("HiZ geometry pooled loot");objects.Add(lootObject);lootObject.SetActive(false);var loot=lootObject.AddComponent<EFT.Interactive.LootItem>();var lootMesh=Cube("HiZ geometry loot mesh");lootMesh.transform.SetParent(lootObject.transform,false);var lootEntry=Add(lootMesh);var lootRenderer=lootMesh.GetComponent<MeshRenderer>();int lootIndex=((Dictionary<MeshRenderer,int>)KitGet(engine,"_rendererIndex"))[lootRenderer];MarkOwned(lootEntry,lootIndex,lootRenderer);
    Call(engine,"BeforeOwnerMutation",loot,true);Check(!lootRenderer.forceRenderingOff&&(bool)KitGet(lootEntry,"retired"),"pool return restores and retires old loot incarnation");
    Call(engine,"AfterOwnerMutation",loot,false);Check(!((HashSet<Component>)KitGet(engine,"_queuedOwners")).Contains(loot),"nested pool callbacks cannot revive retired loot");Call(engine,"AfterOwnerMutation",loot,true);Check(!((HashSet<Component>)KitGet(engine,"_retiredOwners")).Contains(loot),"new Init reopens owner incarnation");
    Call(engine,"RefreshCoverage");Check(((HashSet<Component>)KitGet(engine,"_queuedOwners")).Contains(loot),"inactive freshly initialized loot remains queued for activation");
    // A queued candidate not visited by the background budget must still have
    // its current geometry checked before a future frame can hide it.
    var delayedObject=Cube("HiZ delayed dynamic candidate");var delayedEntry=Add(delayedObject);var delayedRenderer=delayedObject.GetComponent<MeshRenderer>();int delayedIndex=((Dictionary<MeshRenderer,int>)KitGet(engine,"_rendererIndex"))[delayedRenderer];
    var cfg=KitSettingsOf(engine);KitSet(KitGet(cfg,"HideBudget"),"_typedValue",0);Consume(Slot(delayedIndex,(int)KitGet(delayedEntry,"version")));Check((bool)KitGet(delayedEntry,"waiting")&&!delayedRenderer.forceRenderingOff,"dynamic hide can wait for budgeted admission");
    delayedObject.transform.position=new Vector3(50,0,0);KitSet(engine,"_budgetFrame",-1);KitSet(KitGet(cfg,"HideBudget"),"_typedValue",256);Call(engine,"PumpSuppression",false);
    Check(!delayedRenderer.forceRenderingOff&&!(bool)KitGet(delayedEntry,"pending")&&!(bool)KitGet(delayedEntry,"admitted"),"queued hide checks moved geometry even outside background refresh budget");
    Consume(Slot(delayedIndex,(int)KitGet(delayedEntry,"version")));Check(delayedRenderer.forceRenderingOff,"fresh proof at new position can hide afterward");Call(engine,"RestoreAll");
    // Diagnostic storage must cover reserve slots, and index reuse must not
    // silently attach old events to the replacement renderer's name.
    Call(engine,"StartTrace","fixture-"+Guid.NewGuid().ToString("N"),8);var traceSlot=Slot(delayedIndex,(int)KitGet(delayedEntry,"version"));KitSet(engine,"_retained",traceSlot);Call(engine,"TraceFrameBegin",traceSlot);Call(engine,"TraceClassification",delayedIndex,(byte)0);Call(engine,"TraceClassification",delayedIndex,(byte)1);
    var trace=KitGet(engine,"_trace");Check(((byte[])KitGet(trace,"previous")).Length==16,"trace includes late membership reserve");
    Call(engine,"RetireEntry",delayedIndex);var replacementObject=Cube("HiZ trace replacement");var replacementEntry=Add(replacementObject);int replacementIndex=((Dictionary<MeshRenderer,int>)KitGet(engine,"_rendererIndex"))[replacementObject.GetComponent<MeshRenderer>()];Check(replacementIndex==delayedIndex,"trace test reuses the same numeric slot");Call(engine,"TraceClassification",replacementIndex,(byte)0);Call(engine,"TraceClassification",replacementIndex,(byte)1);
    Check(((string)Call(engine,"ExportTrace")).Contains("identityChangedSlots=1"),"trace reports renderer identity reuse");
    KitSet(engine,"_smallDistanceEnabled",true);KitSet(engine,"_smallDiameter",.2f);var tiny=Cube("HiZ physically tiny candidate");tiny.transform.localScale=Vector3.one*.05f;Add(tiny);int tinyIndex=((Dictionary<MeshRenderer,int>)KitGet(engine,"_rendererIndex"))[tiny.GetComponent<MeshRenderer>()];var tinyBox=((Array)KitGet(engine,"_boxes")).GetValue(tinyIndex);
    Check(((uint)KitGet(tinyBox,"tag")&256u)!=0&&((Vector3)KitGet(tinyBox,"extent")).magnitude>.2f,"small-object tag uses unpadded physical bounds");KitSet(engine,"_smallDistanceEnabled",false);
    var ancestor=new GameObject("HiZ ancestor adoption fixture");objects.Add(ancestor);var middle=new GameObject("HiZ unchanged immediate parent");objects.Add(middle);middle.transform.SetParent(ancestor.transform,false);var adopted=Cube("HiZ player adoption mesh");adopted.transform.SetParent(middle.transform,false);var adoptedEntry=Add(adopted);var adoptedRenderer=adopted.GetComponent<MeshRenderer>();int adoptedIndex=((Dictionary<MeshRenderer,int>)KitGet(engine,"_rendererIndex"))[adoptedRenderer];Consume(Slot(adoptedIndex,(int)KitGet(adoptedEntry,"version")));
    var playerRoot=new GameObject("HiZ inactive player ancestry fixture");objects.Add(playerRoot);playerRoot.SetActive(false);playerRoot.AddComponent<EFT.Player>();var oldMatrix=adoptedRenderer.localToWorldMatrix;var oldParent=adopted.transform.parent;var oldAnchorParent=(Transform)KitGet(adoptedEntry,"anchorParent");ancestor.transform.SetParent(playerRoot.transform,true);
    Check(adoptedRenderer.localToWorldMatrix==oldMatrix&&adopted.transform.parent==oldParent&&((Transform)KitGet(adoptedEntry,"anchor")).parent==oldAnchorParent,"ancestor adoption can preserve immediate parents and world matrix");
    Check((bool)Call(engine,"RejectPlayerAncestry",adoptedIndex)&&!adoptedRenderer.forceRenderingOff&&!(bool)KitGet(adoptedEntry,"owned"),"direct ancestry gate releases held renderer beneath a player");
    ancestor.transform.SetParent(null,true);KitSet(engine,"_coverageFrame",-1);Call(engine,"RefreshCoverage");Check(!(bool)KitGet(adoptedEntry,"attachedToPlayer"),"detached dynamic object can regain coverage");
    for(int i=0;i<18;i++)Add(Cube("HiZ bounded capacity "+i));Check((long)KitGet(engine,"DynamicCapacityDrops")>0&&entries.Count==16,"capacity exhaustion stays bounded and leaves new objects visible");
    foreach(var item in objects.Where(o=>o!=null&&o.name.StartsWith("HiZ bounded capacity")))Check(!item.GetComponent<MeshRenderer>().forceRenderingOff,"overflow path does not claim renderer flags");
    Call(engine,"RestoreAll");Check(((List<int>)KitGet(engine,"_owned")).Count==0,"all fixture ownership released");
    var result="COVERAGE_GEOMETRY_FIXTURE_PASS checks="+checks+"; movement, mesh replacement, incarnation reuse, dirty uploads, owner adoption, windows, pre-mutation/pool restoration, deferred activation and capacity fail-open. CPU-only; no live coverage/performance acceptance.";
    System.IO.File.WriteAllText("@@OUT@@/coverage-geometry-fixture-"+a.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{useRoot.Invoke(null,new object[]{null});KitSet(modPaths,"_pluginDir",null);Call(engine,"RestoreAll");foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);if(replacement!=null)Object.DestroyImmediate(replacement);}
