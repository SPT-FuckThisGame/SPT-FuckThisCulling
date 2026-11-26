// Editor bridge method body. CPU/native Harmony execution only: no render, GPU, stepping or installation.
const string root="@@REPO@@";
@@FIXTURE_KIT@@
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
var harmonyType=harmonyAssembly.GetType("HarmonyLib.Harmony",true);
int checks=0;
void Check(bool okay,string message){checks++;if(!okay)throw new Exception("Coverage hook fixture: "+message);}
int OwnedPatches(MethodBase method,string category)
{
    var info=KitCall(harmonyType,"GetPatchInfo",method);
    if(info==null)return 0;
    int count=0;
    foreach(var patch in (System.Collections.IEnumerable)KitGet(info,category))
        if((string)KitGet(patch,"owner")==ownerId)count++;
    return count;
}
var targets=new Dictionary<MethodBase,bool>();
for(var resolution=(System.Collections.IEnumerator)KitCall(lifecycleType,"ResolveTargetSteps",targets);resolution.MoveNext();){}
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
object Registry()
{
    // Entries not overridden take their real defaults; the old hand-built host left them null and the engine fell back to constants,
    // so pin the ones AddCandidate/Walk/RestoreAll/preparation read to those former fallbacks.
    var settings=KitSettings(assembly,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("PreservedShadowRadius",0f),("BoundsScale",1.05f),("BoundsPadding",.75f),("StaticBoundsPadding",-1f),("DisableHiddenLodGroups",false),("PreservedShadowMinDiameter",0f));
    var registry=KitEngine(assembly,16,settings,KitHost(assembly,null,"D"),null);
    // The kit binds the PC detail hooks on its gate; the old registry left the gate unhooked.
    KitUnbindGateObserver(registry);
    return registry;
}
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
    var beforeOwner=KitOwner(registry,"BeforeOwnerMutation");var afterOwner=KitOwner(registry,"AfterOwnerMutation");
    var registryBefore=(Action<Component,bool>)Delegate.CreateDelegate(typeof(Action<Component,bool>),beforeOwner,beforeOwner.GetType().GetMethod("BeforeOwnerMutation",members));
    var registryAfter=(Action<Component,bool>)Delegate.CreateDelegate(typeof(Action<Component,bool>),afterOwner,afterOwner.GetType().GetMethod("AfterOwnerMutation",members));
    KitCall(lifecycle,"AttachHandoff",registryBefore,registryAfter,failure);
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
    int ignored=(int)KitGet(lifecycle,"FilteredPlayerEvents");
    int generation=(int)KitGet(lifecycle,"MutationGeneration");
    int journalScans=(int)KitGet(lifecycle,"JournalRendererScans");
    long lookupScans=KitStat(KitOwner(registry,"OwnerLookupScans"),"OwnerLookupScans");
    int queueCount=(int)KitGet(KitRegistry(registry),"OwnerQueueCount");
    long allocationProbe=GC.GetAllocatedBytesForCurrentThread();var probe=new byte[8192];
    bool allocationAvailable=GC.GetAllocatedBytesForCurrentThread()-allocationProbe>=8192;GC.KeepAlive(probe);
    // Warm native lookups and delegate dispatch before the allocation interval.
    for(int n=0;n<32;n++){hookBefore(weapon,false);hookAfter(weapon,false);hookBefore(ammo,true);hookAfter(ammo,true);}
    long allocatedBefore=GC.GetAllocatedBytesForCurrentThread();
    for(int n=0;n<512;n++){hookBefore(weapon,false);hookAfter(weapon,false);hookBefore(ammo,true);hookAfter(ammo,true);}
    long heldAllocated=GC.GetAllocatedBytesForCurrentThread()-allocatedBefore;
    Check(!allocationAvailable||heldAllocated==0,"warmed held weapon/ammo dispatcher events allocate no managed memory");
    Check((int)KitGet(lifecycle,"FilteredPlayerEvents")>ignored,"held events take the early filter");
    Check((int)KitGet(lifecycle,"MutationGeneration")==generation&&((HashSet<Component>)KitGet(lifecycle,"_changedOwners")).Count==0&&
        ((HashSet<MeshRenderer>)KitGet(lifecycle,"_changedRenderers")).Count==0,"held gear never journals owners/renderers or changes generation");
    Check((int)KitGet(lifecycle,"JournalRendererScans")==journalScans&&KitStat(KitOwner(registry,"OwnerLookupScans"),"OwnerLookupScans")==lookupScans,
        "held bot weapon/ammo and player Init never scan descendants");
    Check((int)KitGet(KitRegistry(registry),"OwnerQueueCount")==queueCount&&
        ((HashSet<Component>)KitGet(KitRegistry(registry),"_retiredOwners")).Count==0,"held events do not grow discovery or retired-owner collections");
    var pooledObject=Inactive("irrelevant pooled equipment");var pooled=pooledObject.AddComponent<EFT.Interactive.LootItem>();
    hookBefore(pooled,true);
    int poolGeneration=(int)KitGet(lifecycle,"MutationGeneration"),poolScans=(int)KitGet(lifecycle,"JournalRendererScans");
    for(int n=0;n<32;n++){hookBefore(pooled,false);hookAfter(pooled,false);}
    Check((int)KitGet(lifecycle,"MutationGeneration")==poolGeneration&&(int)KitGet(lifecycle,"JournalRendererScans")==poolScans&&
        KitStat(KitOwner(registry,"OwnerLookupScans"),"OwnerLookupScans")==lookupScans&&(int)KitGet(KitRegistry(registry),"OwnerQueueCount")==queueCount,
        "inactive returned pool gear cannot journal repeatedly, discover descendants or enqueue nested mutations");
    // An inactive, previously registered world item is still restored on adoption.
    // Keeping it inactive avoids native LootItem Awake/OnEnable gameplay setup.
    var world=Inactive("world loot pickup");var worldOwner=world.AddComponent<EFT.Interactive.LootItem>();
    var detail=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(detail);detail.transform.SetParent(world.transform,false);
    var renderer=detail.GetComponent<MeshRenderer>();
    int index=KitAddCandidate(registry,renderer);var incarnation=KitIncarnation(registry,index);
    // No engine method claims a renderer without proof traffic, so seed the ledger through RendererSuppression's private writer.
    var ledgerWriter=KitLedgerWriter(registry);
    KitCall(ledgerWriter,"SetOwned",index,true);KitCall(ledgerWriter,"CaptureBaseline",index,renderer.shadowCastingMode);
    KitCall(ledgerWriter,"SetAppliedShadow",index,renderer.shadowCastingMode);
    KitCall(ledgerWriter,"AddOwned",index);KitCall(ledgerWriter,"IncrementSuppressed",KitKind(registry,index));
    renderer.forceRenderingOff=true;
    // The lifecycle's owner lookup fills the registry's single gather buffer and reports the count; the buffer is reused across lookups.
    var gather=(Func<Component,bool,int>)Delegate.CreateDelegate(typeof(Func<Component,bool,int>),KitLifecycle(registry),KitLifecycle(registry).GetType().GetMethod("GatherOwners",members));
    var gatherBuffer=(List<int>)KitGet(KitRegistry(registry),"_gathered");
    Check(gather(worldOwner,false)==1&&gatherBuffer.Count==1&&ReferenceEquals(gatherBuffer,KitGet(KitRegistry(registry),"_gathered"))&&gather(worldOwner,false)==1,"known owner lookup reuses its mutation-safe snapshot buffer");
    long knownAllocatedBefore=GC.GetAllocatedBytesForCurrentThread();
    for(int n=0;n<512;n++)gather(worldOwner,false);
    long knownAllocated=GC.GetAllocatedBytesForCurrentThread()-knownAllocatedBefore;
    Check(!allocationAvailable||knownAllocated==0,"warmed known-owner snapshots allocate no arrays or lists per lookup");
    long restorations=KitStat(KitOwner(registry,"CoverageRestorations"),"CoverageRestorations"),invalidations=KitStat(KitOwner(registry,"CoverageInvalidations"),"CoverageInvalidations");
    world.transform.SetParent(bot.transform,false);hookBefore(worldOwner,false);hookAfter(worldOwner,false);
    Check(!renderer.forceRenderingOff&&KitRetired(registry,index)&&!KitOwned(registry,index),"pickup restores and retires previously tracked world loot synchronously");
    for(int n=0;n<32;n++){hookBefore(worldOwner,false);hookAfter(worldOwner,false);}
    Check(KitStat(KitOwner(registry,"CoverageRestorations"),"CoverageRestorations")==restorations+1&&KitStat(KitOwner(registry,"CoverageInvalidations"),"CoverageInvalidations")==invalidations+1,
        "player adoption restores/invalidates its membership exactly once");
    Check(KitSlotOf(registry,renderer)<0&&
        !((HashSet<Component>)KitGet(KitRegistry(registry),"_queuedOwners")).Contains(worldOwner),"held adopted loot has no live membership or discovery queue entry");
    world.transform.SetParent(null,false);hookAfter(worldOwner,true);
    Check(((HashSet<Component>)KitGet(KitRegistry(registry),"_queuedOwners")).Contains(worldOwner),"dropped inactive loot reopens discovery pending world activation");
    // Use the queue's existing world walk directly while inactive, as in the other
    // CPU registry fixtures; this avoids stepping/activating gameplay components.
    KitCallAny(registry,"Walk",world.transform,false);
    var replacementIndex=KitSlotOf(registry,renderer);
    Check(KitIncarnation(registry,replacementIndex)!=incarnation&&!KitRetired(registry,replacementIndex),"dropped loot world walk registers a fresh incarnation");
    var heldDetail=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(heldDetail);heldDetail.transform.SetParent(gear.transform,false);
    var heldRenderer=heldDetail.GetComponent<MeshRenderer>();
    bot.transform.SetParent(world.transform,false);hookAfter(worldOwner,true);
    Check(!((HashSet<MeshRenderer>)KitGet(lifecycle,"_changedRenderers")).Contains(heldRenderer),
        "world-owner journal capture prunes nested player subtrees");
    var preparation=Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.StartupPreparation",true),true);KitCall(preparation,"AddRoot",bot.transform,false);
    Check(((System.Collections.ICollection)KitGet(preparation,"_walker._stack")).Count==0,"preparation rejects a player root without traversing equipment");
    KitCall(preparation,"AddRoot",world.transform,false);KitCall(preparation,"Advance",double.MaxValue);
    Check((int)KitGet(preparation,"Count")==1,"mixed world/player preparation visits world detail but prunes the bot branch");
    KitCall(preparation,"Cancel");
    KitRestoreAll(registry);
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
