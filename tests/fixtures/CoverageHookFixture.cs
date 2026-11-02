// Editor bridge method body. CPU/native Harmony execution only: no render, GPU, stepping or installation.
const string root="@@REPO@@";
const string core="@@SPT@@/BepInEx/core/";
string ownerId=null;
const BindingFlags members=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
const BindingFlags statics=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static;
Assembly.LoadFrom(core+"BepInEx.dll");
Assembly.LoadFrom(core+"Mono.Cecil.dll");
Assembly.LoadFrom(core+"MonoMod.Utils.dll");
Assembly.LoadFrom(core+"MonoMod.RuntimeDetour.dll");
var harmonyAssembly=Assembly.LoadFrom(core+"0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var lifecycleType=assembly.GetType("FuckThisCulling.Engine.CoverageLifecycle",true);ownerId=(string)assembly.GetType("FuckThisCulling.PluginInfo",true).GetField("Guid",statics).GetRawConstantValue()+".coverage";
var getPatchInfo=harmonyAssembly.GetType("HarmonyLib.Harmony",true).GetMethod("GetPatchInfo",statics,null,new[]{typeof(MethodBase)},null);
int checks=0;
void Check(bool okay,string message){checks++;if(!okay)throw new Exception("Coverage hook fixture: "+message);}
object Member(object obj,string name)
{
    var field=obj.GetType().GetField(name,members);
    return field!=null?field.GetValue(obj):obj.GetType().GetProperty(name,members).GetValue(obj);
}
int OwnedPatches(MethodBase method,string category)
{
    var info=getPatchInfo.Invoke(null,new object[]{method});
    if(info==null)return 0;
    int count=0;
    foreach(var patch in (System.Collections.IEnumerable)Member(info,category))
        if((string)Member(patch,"owner")==ownerId)count++;
    return count;
}
var targets=new Dictionary<MethodBase,bool>();
for(var resolution=(System.Collections.IEnumerator)lifecycleType.GetMethod("ResolveTargetSteps",statics).Invoke(null,new object[]{targets});resolution.MoveNext();){}
Check(targets.Count>0,"runtime resolves a nonempty hook contract");
foreach(var target in targets)
    Check(OwnedPatches(target.Key,"Prefixes")==0&&OwnedPatches(target.Key,"Postfixes")==0,
        "no existing coverage owner may be displaced: "+target.Key.DeclaringType.FullName+"."+target.Key.Name);
var objects=new List<GameObject>();
object lifecycle=null;
var failures=new List<Exception>();
var events=new List<string>();
EFT.Interactive.LootItem loot=null;
EFT.Interactive.WorldInteractiveObject door=null;
MeshRenderer lootRenderer=null,doorRenderer=null;
bool lootBeforeDisabled=false,lootBeforeReleased=false,lootAfterEnabled=false,lootAfterInitialized=false;
bool doorBeforeReleased=false,doorAfterInitialized=false;
GameObject Inactive(string name){var go=new GameObject(name);go.SetActive(false);objects.Add(go);return go;}
object Empty(Type type)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
void Set(object obj,string name,object value)=>obj.GetType().GetField(name,members).SetValue(obj,value);
object Call(object obj,string name,params object[] args)=>obj.GetType().GetMethod(name,members).Invoke(obj,args);
var engineType=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var pluginType=assembly.GetType("FuckThisCulling.Plugin",true);
var configType=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
object Config<T>(T value){var result=Empty(configType.MakeGenericType(typeof(T)));Set(result,"_typedValue",value);return result;}
object Registry()
{
    var host=Empty(pluginType);Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode"),"D"));
    foreach(string name in new[]{"CullLoot","CullMovables","CullWindows","IncludePanes"})Set(host,name,Config(true));
    Set(host,"KeepShadows",Config(false));Set(host,"BoundsScale",Config(1.05f));Set(host,"BoundsPadding",Config(.75f));
    var registry=Empty(engineType);Set(registry,"_host",host);
    Set(registry,"_pc",Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate"),true));
    Set(registry,"_mask",-1);Set(registry,"_registryReady",true);Set(registry,"_generation",1);Set(registry,"_pendingHead",-1);Set(registry,"_pendingTail",-1);
    foreach(string name in new[]{"_entries","_owned","_desired","_retry","_waiting","_levels","_rendererIndex","_ownerEntries","_scanSeen","_dynamicEntries","_dirtyBounds","_freeDynamicEntries","_ownerQueue","_queuedOwners","_retiredOwners","_activationDeadline"})
    {var field=engineType.GetField(name,members);field.SetValue(registry,Activator.CreateInstance(field.FieldType));}
    foreach(string name in new[]{"Eligible","InFrustum","Suppressed","AlreadyDisabled"})Set(registry,name,new int[3]);
    Set(registry,"_boxes",Array.CreateInstance(engineType.GetNestedType("Box",BindingFlags.NonPublic),16));
    Set(registry,"_slots",Array.CreateInstance(engineType.GetNestedType("Slot",BindingFlags.NonPublic),3));
    Set(registry,"_applyQueue",new int[16]);
    Set(registry,"_deltaCache",Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),members,null,new object[]{16},null));
    return registry;
}
void Register(object registry,MeshRenderer renderer)=>Call(registry,"AddCandidate",renderer,renderer.GetComponent<MeshFilter>(),renderer.sharedMaterials);
try
{
    // Add components only to inactive objects, preventing Unity Awake/OnEnable gameplay setup.
    var lootObject=Inactive("FuckThisCulling coverage hook loot");
    loot=lootObject.AddComponent<EFT.Interactive.LootItem>();
    var lootChild=Inactive("FuckThisCulling coverage hook loot renderer");lootChild.transform.SetParent(lootObject.transform,false);
    lootRenderer=lootChild.AddComponent<MeshRenderer>();loot._renderers.Add(lootRenderer);
    var doorParent=Inactive("FuckThisCulling coverage hook door parent");
    var doorObject=Inactive("FuckThisCulling coverage hook door");doorObject.transform.SetParent(doorParent.transform,false);
    doorObject.AddComponent<BoxCollider>();
    door=doorObject.AddComponent<EFT.Interactive.WorldInteractiveObject>();
    door._doorState=EFT.Interactive.EDoorState.Shut;
    var doorChild=Inactive("FuckThisCulling coverage hook door renderer");doorChild.transform.SetParent(doorObject.transform,false);
    doorRenderer=doorChild.AddComponent<MeshRenderer>();
    Action<Component,bool> before=(component,retire)=>
    {
        if(component==loot)
        {
            events.Add("loot.before:"+retire);
            lootBeforeDisabled=!lootRenderer.enabled;
            lootRenderer.forceRenderingOff=false;
            lootBeforeReleased=!lootRenderer.forceRenderingOff;
        }
        if(component==door)
        {
            events.Add("door.before:"+retire);
            doorRenderer.forceRenderingOff=false;
            doorBeforeReleased=!doorRenderer.forceRenderingOff;
        }
    };
    Action<Component,bool> after=(component,initialized)=>
    {
        if(component==loot)
        {
            events.Add("loot.after:"+initialized);
            lootAfterEnabled=lootRenderer.enabled;
            lootAfterInitialized=initialized;
        }
        if(component==door)
        {
            events.Add("door.after:"+initialized);
            doorAfterInitialized=initialized;
        }
    };
    Action<Exception> failure=error=>failures.Add(error);
    var constructor=lifecycleType.GetConstructors(members).Single(candidate=>
    {
        var parameters=candidate.GetParameters();
        return parameters.Length==3&&parameters[0].ParameterType==before.GetType()
            &&parameters[1].ParameterType==after.GetType()&&parameters[2].ParameterType==failure.GetType();
    });
    lifecycle=constructor.Invoke(new object[]{before,after,failure});
    foreach(var target in targets)
    {
        string label=target.Key.DeclaringType.FullName+"."+target.Key.Name;
        Check(OwnedPatches(target.Key,"Prefixes")==1,"one owned prefix: "+label);
        Check(OwnedPatches(target.Key,"Postfixes")== (target.Value?0:1),"correct owned postfix contract: "+label);
    }
    lootRenderer.enabled=false;lootRenderer.forceRenderingOff=true;events.Clear();
    loot.MakeVisible(true);
    Check(events.SequenceEqual(new[]{"loot.before:False","loot.after:False"}),"actual MakeVisible executes prefix, original, postfix once");
    Check(lootBeforeDisabled&&lootBeforeReleased,"loot prefix sees disabled renderer and releases suppression");
    Check(lootAfterEnabled&&!lootAfterInitialized&&lootRenderer.enabled&&!lootRenderer.forceRenderingOff,
        "native MakeVisible enables renderer before noninitializing postfix");
    doorRenderer.forceRenderingOff=true;events.Clear();
    door.CurrentAngle=17f;
    Check(events.SequenceEqual(new[]{"door.before:False","door.after:False"}),"actual angle setter executes both hooks once");
    Check(doorBeforeReleased&&!doorAfterInitialized&&door.CurrentAngle==17f&&!doorRenderer.forceRenderingOff,
        "angle setter mutates native state between hooks");
    events.Clear();doorAfterInitialized=false;
    // Invoke the real managed OnEnable directly while inactive. No scene activation or Editor step.
    door.OnEnable();
    Check(events.Count>=4&&events[0]=="door.before:False"&&events[events.Count-1]=="door.after:True",
        "OnEnable wraps its nested angle mutation and ends with initialization callback");
    Check(doorAfterInitialized&&door.CurrentAngle==door.GetAngle(EFT.Interactive.EDoorState.Shut),
        "pool reuse OnEnable postfix sees completed native initialization");
    Check(failures.Count==0,"no hook failure handler errors");
    // The dangerous gameplay methods (Init, pool return, physics and network
    // packets) all use these same dispatchers. Exercise their hook phases without
    // game item/network initialization or a Unity scene step.
    var registry=Registry();
    var registryBefore=(Action<Component,bool>)Delegate.CreateDelegate(typeof(Action<Component,bool>),registry,engineType.GetMethod("BeforeOwnerMutation",members));
    var registryAfter=(Action<Component,bool>)Delegate.CreateDelegate(typeof(Action<Component,bool>),registry,engineType.GetMethod("AfterOwnerMutation",members));
    lifecycleType.GetMethod("AttachHandoff",members).Invoke(lifecycle,new object[]{registryBefore,registryAfter,failure});
    var hookBefore=(Action<Component,bool>)Delegate.CreateDelegate(typeof(Action<Component,bool>),lifecycle,lifecycleType.GetMethod("Before",members));
    var hookAfter=(Action<Component,bool>)Delegate.CreateDelegate(typeof(Action<Component,bool>),lifecycle,lifecycleType.GetMethod("After",members));
    var bot=Inactive("FuckThisCulling bot-like player");var player=bot.AddComponent<EFT.Player>();
    var gear=Inactive("bot weapon");gear.transform.SetParent(bot.transform,false);
    var weapon=gear.AddComponent<EFT.Interactive.LootItem>();
    var ammoObject=Inactive("bot weapon ammo");ammoObject.transform.SetParent(gear.transform,false);
    var ammo=ammoObject.AddComponent<EFT.Interactive.LootItem>();
    foreach(var held in new[]{weapon,ammo})
    {
        // MakeVisible is also exercised through the actual installed Harmony hook.
        held.MakeVisible(true);
        hookBefore(held,false);hookAfter(held,true); // Init
        hookBefore(held,true);                     // pool return
        hookBefore(held,false);hookAfter(held,false); // physics
        hookBefore(held,false);hookAfter(held,false); // ApplyNetPacket-like mutation
    }
    hookBefore(player,false);hookAfter(player,true);
    int ignored=(int)Member(lifecycle,"FilteredPlayerEvents");
    int generation=(int)Member(lifecycle,"MutationGeneration");
    int journalScans=(int)Member(lifecycle,"JournalRendererScans");
    int lookupScans=(int)Member(registry,"OwnerLookupScans");
    int queueCount=((Queue<Component>)Member(registry,"_ownerQueue")).Count;
    long allocationProbe=GC.GetAllocatedBytesForCurrentThread();var probe=new byte[8192];
    bool allocationAvailable=GC.GetAllocatedBytesForCurrentThread()-allocationProbe>=8192;GC.KeepAlive(probe);
    // Warm native lookups and delegate dispatch before the allocation interval.
    for(int n=0;n<32;n++){hookBefore(weapon,false);hookAfter(weapon,false);hookBefore(ammo,true);hookAfter(ammo,true);}
    long allocatedBefore=GC.GetAllocatedBytesForCurrentThread();
    for(int n=0;n<512;n++){hookBefore(weapon,false);hookAfter(weapon,false);hookBefore(ammo,true);hookAfter(ammo,true);}
    long heldAllocated=GC.GetAllocatedBytesForCurrentThread()-allocatedBefore;
    Check(!allocationAvailable||heldAllocated==0,"warmed held weapon/ammo dispatcher events allocate no managed memory");
    Check((int)Member(lifecycle,"FilteredPlayerEvents")>ignored,"held events take the early filter");
    Check((int)Member(lifecycle,"MutationGeneration")==generation&&((HashSet<Component>)Member(lifecycle,"ChangedOwners")).Count==0&&
        ((HashSet<MeshRenderer>)Member(lifecycle,"ChangedRenderers")).Count==0,"held gear never journals owners/renderers or changes generation");
    Check((int)Member(lifecycle,"JournalRendererScans")==journalScans&&(int)Member(registry,"OwnerLookupScans")==lookupScans,
        "held bot weapon/ammo and player Init never scan descendants");
    Check(((Queue<Component>)Member(registry,"_ownerQueue")).Count==queueCount&&
        ((HashSet<Component>)Member(registry,"_retiredOwners")).Count==0,"held events do not grow discovery or retired-owner collections");
    var pooledObject=Inactive("irrelevant pooled equipment");var pooled=pooledObject.AddComponent<EFT.Interactive.LootItem>();
    hookBefore(pooled,true);
    int poolGeneration=(int)Member(lifecycle,"MutationGeneration"),poolScans=(int)Member(lifecycle,"JournalRendererScans");
    for(int n=0;n<32;n++){hookBefore(pooled,false);hookAfter(pooled,false);}
    Check((int)Member(lifecycle,"MutationGeneration")==poolGeneration&&(int)Member(lifecycle,"JournalRendererScans")==poolScans&&
        (int)Member(registry,"OwnerLookupScans")==lookupScans&&((Queue<Component>)Member(registry,"_ownerQueue")).Count==queueCount,
        "inactive returned pool gear cannot journal repeatedly, discover descendants or enqueue nested mutations");
    // An inactive, previously registered world item is still restored on adoption.
    // Keeping it inactive avoids native LootItem Awake/OnEnable gameplay setup.
    var world=Inactive("world loot pickup");var worldOwner=world.AddComponent<EFT.Interactive.LootItem>();
    var detail=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(detail);detail.transform.SetParent(world.transform,false);
    var renderer=detail.GetComponent<MeshRenderer>();Register(registry,renderer);
    var entries=(System.Collections.IList)Member(registry,"_entries");
    var index=((Dictionary<MeshRenderer,int>)Member(registry,"_rendererIndex"))[renderer];var entry=entries[index];
    Set(entry,"owned",true);Set(entry,"ownedIndex",0);Set(entry,"oldForce",false);
    Set(entry,"oldShadow",renderer.shadowCastingMode);Set(entry,"appliedShadow",renderer.shadowCastingMode);
    ((List<int>)Member(registry,"_owned")).Add(index);((int[])Member(registry,"Suppressed"))[(byte)Member(entry,"kind")]++;
    renderer.forceRenderingOff=true;
    var lookup=(Func<Component,List<int>>)Delegate.CreateDelegate(typeof(Func<Component,List<int>>),registry,engineType.GetMethod("OwnerIndices",members));
    var firstBuffer=lookup(worldOwner);Check(firstBuffer.Count==1&&ReferenceEquals(firstBuffer,lookup(worldOwner)),"known owner lookup reuses its mutation-safe snapshot buffer");
    long knownAllocatedBefore=GC.GetAllocatedBytesForCurrentThread();
    for(int n=0;n<512;n++)lookup(worldOwner);
    long knownAllocated=GC.GetAllocatedBytesForCurrentThread()-knownAllocatedBefore;
    Check(!allocationAvailable||knownAllocated==0,"warmed known-owner snapshots allocate no arrays or lists per lookup");
    long restorations=(long)Member(registry,"CoverageRestorations"),invalidations=(long)Member(registry,"CoverageInvalidations");
    world.transform.SetParent(bot.transform,false);hookBefore(worldOwner,false);hookAfter(worldOwner,false);
    Check(!renderer.forceRenderingOff&&(bool)Member(entry,"retired")&&!(bool)Member(entry,"owned"),"pickup restores and retires previously tracked world loot synchronously");
    for(int n=0;n<32;n++){hookBefore(worldOwner,false);hookAfter(worldOwner,false);}
    Check((long)Member(registry,"CoverageRestorations")==restorations+1&&(long)Member(registry,"CoverageInvalidations")==invalidations+1,
        "player adoption restores/invalidates its membership exactly once");
    Check(!((Dictionary<MeshRenderer,int>)Member(registry,"_rendererIndex")).ContainsKey(renderer)&&
        !((HashSet<Component>)Member(registry,"_queuedOwners")).Contains(worldOwner),"held adopted loot has no live membership or discovery queue entry");
    world.transform.SetParent(null,false);hookAfter(worldOwner,true);
    Check(((HashSet<Component>)Member(registry,"_queuedOwners")).Contains(worldOwner),"dropped inactive loot reopens discovery pending world activation");
    // Use the queue's existing world walk directly while inactive, as in the other
    // CPU registry fixtures; this avoids stepping/activating gameplay components.
    Call(registry,"Walk",world.transform,false);
    var replacementIndex=((Dictionary<MeshRenderer,int>)Member(registry,"_rendererIndex"))[renderer];
    Check(!ReferenceEquals(entries[replacementIndex],entry)&&!(bool)Member(entries[replacementIndex],"retired"),"dropped loot world walk registers a fresh incarnation");
    var heldDetail=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(heldDetail);heldDetail.transform.SetParent(gear.transform,false);
    var heldRenderer=heldDetail.GetComponent<MeshRenderer>();
    bot.transform.SetParent(world.transform,false);hookAfter(worldOwner,true);
    Check(!((HashSet<MeshRenderer>)Member(lifecycle,"ChangedRenderers")).Contains(heldRenderer),
        "world-owner journal capture prunes nested player subtrees");
    var preparationType=engineType.GetNestedType("StartupPreparation",BindingFlags.NonPublic);
    var preparation=Activator.CreateInstance(preparationType,true);Call(preparation,"AddRoot",bot.transform,false);
    Check(((System.Collections.ICollection)Member(preparation,"_stack")).Count==0,"preparation rejects a player root without traversing equipment");
    Call(preparation,"AddRoot",world.transform,false);Call(preparation,"Advance",double.MaxValue);
    Check((int)Member(preparation,"Count")==1,"mixed world/player preparation visits world detail but prunes the bot branch");
    Call(preparation,"Cancel");
    Call(registry,"RestoreAll");
    Check(failures.Count==0,"player filtering and pickup/drop routing report no failures");
    ((IDisposable)lifecycle).Dispose();lifecycle=null;
    foreach(var target in targets)
        Check(OwnedPatches(target.Key,"Prefixes")==0&&OwnedPatches(target.Key,"Postfixes")==0,
            "Dispose removes own hooks: "+target.Key.DeclaringType.FullName+"."+target.Key.Name);
    events.Clear();lootRenderer.enabled=false;lootRenderer.forceRenderingOff=true;
    loot.MakeVisible(true);
    Check(events.Count==0&&lootRenderer.enabled&&lootRenderer.forceRenderingOff,
        "unpatched original still works and callbacks no longer run");
    lootRenderer.forceRenderingOff=false;
    Check(failures.Count==0,"failure handler remains empty after disposal");
    string result="COVERAGE_HOOK_FIXTURE_PASS checks="+checks+" targets="+targets.Count+
        "; native Harmony ordering/restoration, door initialization, held bot gear early filtering/queue/scan/allocation counters, one-time pickup retirement and dropped world rediscovery, hook removal. CPU-only; no live raid or performance claim.";
    System.IO.File.WriteAllText("@@OUT@@/coverage-hook-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);
    return result;
}
finally
{
    try{if(lifecycle!=null)((IDisposable)lifecycle).Dispose();}
    finally
    {
        if(lootRenderer)lootRenderer.forceRenderingOff=false;
        if(doorRenderer)doorRenderer.forceRenderingOff=false;
        for(int i=objects.Count-1;i>=0;i--)if(objects[i])Object.DestroyImmediate(objects[i]);
    }
}
