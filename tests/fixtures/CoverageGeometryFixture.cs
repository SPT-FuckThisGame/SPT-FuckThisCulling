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
var engine=Engine(16);var entries=(System.Collections.IList)Get(engine,"_entries");int token=0;
object Add(GameObject go){var r=go.GetComponent<MeshRenderer>();Call(engine,"AddCandidate",r,go.GetComponent<MeshFilter>(),r.sharedMaterials);return ((Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex")).TryGetValue(r,out int index)?entries[index]:null;}
object Slot(int index,int version){var s=Activator.CreateInstance(slotType,true);Set(s,"token",++token);var versions=new int[16];versions[index]=version;Set(s,"entryVersions",versions);var data=new uint[8];data[4+index/4]=1u<<((index&3)*8);Set(s,"data",data);return s;}
void Consume(object slot){Set(engine,"_retained",slot);Call(engine,"ValidateCoverageResult",slot);Call(engine,"ConsumeData",(uint[])Get(slot,"data"),false);}
void MarkOwned(object entry,int index,MeshRenderer r)
{
    Set(entry,"oldForce",false);Set(entry,"oldShadow",UnityEngine.Rendering.ShadowCastingMode.Off);Set(entry,"appliedShadow",UnityEngine.Rendering.ShadowCastingMode.Off);r.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;r.forceRenderingOff=true;
    var owned=(List<int>)Get(engine,"_owned");Set(entry,"owned",true);Set(entry,"ownedIndex",owned.Count);owned.Add(index);((int[])Get(engine,"Suppressed"))[(byte)Get(entry,"kind")]++;
}
var useRoot=a.GetType("FuckThisCulling.ModPaths",true).GetMethod("UseRoot",BindingFlags.Static|BindingFlags.NonPublic);useRoot.Invoke(null,new object[]{"@@OUT@@/coverage-trace-fixture"});
try
{
    var go=Cube("HiZ geometry moving cube");var renderer=go.GetComponent<MeshRenderer>();var e=Add(go);int version=(int)Get(e,"version");
    Check((bool)Get(e,"dynamic"),"late renderer is registered with versioned bounds");Consume(Slot(0,version));Check((bool)Get(e,"owned")&&renderer.forceRenderingOff,"current matching proof hides");
    go.transform.position=new Vector3(.25f,0,0);Call(engine,"RefreshCoverage");Check((bool)Get(e,"owned")&&(int)Get(e,"version")==version,"movement inside the tested padded volume retains valid proof");
    var old=Slot(0,version);go.transform.position=new Vector3(3,2,1);Call(engine,"RefreshCoverage");
    Check(!(bool)Get(e,"owned")&&!renderer.forceRenderingOff&&(int)Get(e,"version")>version,"movement restores and revokes proof");Consume(old);Check(!(bool)Get(e,"owned")&&(((uint[])Get(old,"data"))[4]&3)==2,"old transform proof becomes uncertain");
    Consume(Slot(0,(int)Get(e,"version")));Check((bool)Get(e,"owned"),"settled new transform can be hidden after fresh proof");
    old=Slot(0,(int)Get(e,"version"));replacement=Object.Instantiate(go.GetComponent<MeshFilter>().sharedMesh);go.GetComponent<MeshFilter>().sharedMesh=replacement;Call(engine,"RefreshCoverage");
    Check(!(bool)Get(e,"owned")&&!renderer.forceRenderingOff,"mesh replacement releases owned suppression");Consume(old);Check(!(bool)Get(e,"owned"),"old mesh proof cannot hide replacement");
    Call(engine,"RetireEntry",0);int retiredVersion=(int)Get(e,"version");int dirtyBefore=((List<int>)Get(engine,"_dirtyBounds")).Count;
    var reused=Cube("HiZ geometry reused slot");var reusedRenderer=reused.GetComponent<MeshRenderer>();var newEntry=Add(reused);
    Check(entries.Count==1&&(int)Get(newEntry,"version")>retiredVersion,"reused index has a new incarnation");Check(((List<int>)Get(engine,"_dirtyBounds")).Count==dirtyBefore,"reuse does not duplicate dirty upload indices");
    Consume(old);Check(!(bool)Get(newEntry,"owned")&&!reusedRenderer.forceRenderingOff,"old incarnation cannot affect reused index");
    Consume(Slot(0,(int)Get(newEntry,"version")));Check((bool)Get(newEntry,"owned"),"new incarnation can acquire current proof");
    var windowObject=new GameObject("HiZ geometry ordinary window");objects.Add(windowObject);windowObject.SetActive(false);var window=windowObject.AddComponent<EFT.Interactive.WindowBreaker>();window.Renderer=reusedRenderer;reused.transform.SetParent(windowObject.transform,true);Call(engine,"RefreshCoverage");
    Check(!(bool)Get(newEntry,"owned")&&!reusedRenderer.forceRenderingOff,"inactive/reparented window association restores old ownership");Check((byte)Get(newEntry,"kind")==2&&(EFT.Interactive.WindowBreaker)Get(newEntry,"window")==window,"owner adoption reclassifies window");
    Set(engine,"_nativeGlassActive",false);Check((bool)Call(engine,"CoverageEligible",newEntry),"ordinary intact window is eligible");window.FirstHitPosition=new Vector3(1,2,3);Check(!(bool)Call(engine,"CoverageEligible",newEntry),"damaged original window is excluded");window.FirstHitPosition=null;
    Set(engine,"_nativeGlassActive",true);Check(!(bool)Call(engine,"CoverageEligible",newEntry),"native procedural manager bypass");Set(engine,"_nativeGlassActive",false);
    // A second pane under the same breaker is not WindowBreaker.Renderer; it must still be culled and restored by the owner.
    var siblingPane=Cube("HiZ geometry sibling pane");siblingPane.transform.SetParent(windowObject.transform,true);window.Renderer=siblingPane.GetComponent<MeshRenderer>();
    Check((bool)Call(engine,"CoverageEligible",newEntry),"second pane of an intact window is eligible");window.FirstHitPosition=new Vector3(1,2,3);Check(!(bool)Call(engine,"CoverageEligible",newEntry),"second pane of a damaged window is excluded");window.FirstHitPosition=null;
    MarkOwned(newEntry,0,reusedRenderer);Call(engine,"BeforeOwnerMutation",window,false);Check(!reusedRenderer.forceRenderingOff&&!(bool)Get(newEntry,"owned"),"pre-break mutation restores flags of every pane before native work");
    window.Renderer=reusedRenderer;
    MarkOwned(newEntry,0,reusedRenderer);Call(engine,"BeforeOwnerMutation",window,false);Check(!reusedRenderer.forceRenderingOff&&!(bool)Get(newEntry,"owned"),"pre-break mutation restores flags before native work");
    var lootObject=new GameObject("HiZ geometry pooled loot");objects.Add(lootObject);lootObject.SetActive(false);var loot=lootObject.AddComponent<EFT.Interactive.LootItem>();var lootMesh=Cube("HiZ geometry loot mesh");lootMesh.transform.SetParent(lootObject.transform,false);var lootEntry=Add(lootMesh);var lootRenderer=lootMesh.GetComponent<MeshRenderer>();int lootIndex=((Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex"))[lootRenderer];MarkOwned(lootEntry,lootIndex,lootRenderer);
    Call(engine,"BeforeOwnerMutation",loot,true);Check(!lootRenderer.forceRenderingOff&&(bool)Get(lootEntry,"retired"),"pool return restores and retires old loot incarnation");
    Call(engine,"AfterOwnerMutation",loot,false);Check(!((HashSet<Component>)Get(engine,"_queuedOwners")).Contains(loot),"nested pool callbacks cannot revive retired loot");Call(engine,"AfterOwnerMutation",loot,true);Check(!((HashSet<Component>)Get(engine,"_retiredOwners")).Contains(loot),"new Init reopens owner incarnation");
    Call(engine,"RefreshCoverage");Check(((HashSet<Component>)Get(engine,"_queuedOwners")).Contains(loot),"inactive freshly initialized loot remains queued for activation");
    // A queued candidate not visited by the background budget must still have
    // its current geometry checked before a future frame can hide it.
    var delayedObject=Cube("HiZ delayed dynamic candidate");var delayedEntry=Add(delayedObject);var delayedRenderer=delayedObject.GetComponent<MeshRenderer>();int delayedIndex=((Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex"))[delayedRenderer];
    var host=Get(engine,"_host");Set(Get(host,"HideBudget"),"_typedValue",0);Consume(Slot(delayedIndex,(int)Get(delayedEntry,"version")));Check((bool)Get(delayedEntry,"waiting")&&!delayedRenderer.forceRenderingOff,"dynamic hide can wait for budgeted admission");
    delayedObject.transform.position=new Vector3(50,0,0);Set(engine,"_budgetFrame",-1);Set(Get(host,"HideBudget"),"_typedValue",256);Call(engine,"PumpSuppression",false);
    Check(!delayedRenderer.forceRenderingOff&&!(bool)Get(delayedEntry,"pending")&&!(bool)Get(delayedEntry,"admitted"),"queued hide checks moved geometry even outside background refresh budget");
    Consume(Slot(delayedIndex,(int)Get(delayedEntry,"version")));Check(delayedRenderer.forceRenderingOff,"fresh proof at new position can hide afterward");Call(engine,"RestoreAll");
    // Diagnostic storage must cover reserve slots, and index reuse must not
    // silently attach old events to the replacement renderer's name.
    Call(engine,"StartTrace","fixture-"+Guid.NewGuid().ToString("N"),8);var traceSlot=Slot(delayedIndex,(int)Get(delayedEntry,"version"));Set(engine,"_retained",traceSlot);Call(engine,"TraceFrameBegin",traceSlot);Call(engine,"TraceClassification",delayedIndex,(byte)0);Call(engine,"TraceClassification",delayedIndex,(byte)1);
    var trace=Get(engine,"_trace");Check(((byte[])Get(trace,"previous")).Length==16,"trace includes late membership reserve");
    Call(engine,"RetireEntry",delayedIndex);var replacementObject=Cube("HiZ trace replacement");var replacementEntry=Add(replacementObject);int replacementIndex=((Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex"))[replacementObject.GetComponent<MeshRenderer>()];Check(replacementIndex==delayedIndex,"trace test reuses the same numeric slot");Call(engine,"TraceClassification",replacementIndex,(byte)0);Call(engine,"TraceClassification",replacementIndex,(byte)1);
    Check(((string)Call(engine,"ExportTrace")).Contains("identityChangedSlots=1"),"trace reports renderer identity reuse");
    Set(engine,"_smallDistanceEnabled",true);Set(engine,"_smallDiameter",.2f);var tiny=Cube("HiZ physically tiny candidate");tiny.transform.localScale=Vector3.one*.05f;Add(tiny);int tinyIndex=((Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex"))[tiny.GetComponent<MeshRenderer>()];var tinyBox=((Array)Get(engine,"_boxes")).GetValue(tinyIndex);
    Check(((uint)Get(tinyBox,"tag")&256u)!=0&&((Vector3)Get(tinyBox,"extent")).magnitude>.2f,"small-object tag uses unpadded physical bounds");Set(engine,"_smallDistanceEnabled",false);
    var ancestor=new GameObject("HiZ ancestor adoption fixture");objects.Add(ancestor);var middle=new GameObject("HiZ unchanged immediate parent");objects.Add(middle);middle.transform.SetParent(ancestor.transform,false);var adopted=Cube("HiZ player adoption mesh");adopted.transform.SetParent(middle.transform,false);var adoptedEntry=Add(adopted);var adoptedRenderer=adopted.GetComponent<MeshRenderer>();int adoptedIndex=((Dictionary<MeshRenderer,int>)Get(engine,"_rendererIndex"))[adoptedRenderer];Consume(Slot(adoptedIndex,(int)Get(adoptedEntry,"version")));
    var playerRoot=new GameObject("HiZ inactive player ancestry fixture");objects.Add(playerRoot);playerRoot.SetActive(false);playerRoot.AddComponent<EFT.Player>();var oldMatrix=adoptedRenderer.localToWorldMatrix;var oldParent=adopted.transform.parent;var oldAnchorParent=(Transform)Get(adoptedEntry,"anchorParent");ancestor.transform.SetParent(playerRoot.transform,true);
    Check(adoptedRenderer.localToWorldMatrix==oldMatrix&&adopted.transform.parent==oldParent&&((Transform)Get(adoptedEntry,"anchor")).parent==oldAnchorParent,"ancestor adoption can preserve immediate parents and world matrix");
    Check((bool)Call(engine,"RejectPlayerAncestry",adoptedIndex)&&!adoptedRenderer.forceRenderingOff&&!(bool)Get(adoptedEntry,"owned"),"direct ancestry gate releases held renderer beneath a player");
    ancestor.transform.SetParent(null,true);Set(engine,"_coverageFrame",-1);Call(engine,"RefreshCoverage");Check(!(bool)Get(adoptedEntry,"attachedToPlayer"),"detached dynamic object can regain coverage");
    for(int i=0;i<18;i++)Add(Cube("HiZ bounded capacity "+i));Check((long)Get(engine,"DynamicCapacityDrops")>0&&entries.Count==16,"capacity exhaustion stays bounded and leaves new objects visible");
    foreach(var item in objects.Where(o=>o!=null&&o.name.StartsWith("HiZ bounded capacity")))Check(!item.GetComponent<MeshRenderer>().forceRenderingOff,"overflow path does not claim renderer flags");
    Call(engine,"RestoreAll");Check(((List<int>)Get(engine,"_owned")).Count==0,"all fixture ownership released");
    var result="COVERAGE_GEOMETRY_FIXTURE_PASS checks="+checks+"; movement, mesh replacement, incarnation reuse, dirty uploads, owner adoption, windows, pre-mutation/pool restoration, deferred activation and capacity fail-open. CPU-only; no live coverage/performance acceptance.";
    System.IO.File.WriteAllText("@@OUT@@/coverage-geometry-fixture-"+a.GetName().Version.ToString(3)+".txt",result);return result;
}
finally{useRoot.Invoke(null,new object[]{null});Call(engine,"RestoreAll");foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);if(replacement!=null)Object.DestroyImmediate(replacement);}
