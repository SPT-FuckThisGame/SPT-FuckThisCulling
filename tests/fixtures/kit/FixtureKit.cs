// Fixture kit: a block of constants and local functions that Invoke-Bridge.ps1 pastes into a bridge snippet in place of its FIXTURE_KIT placeholder.
// Conventions
// - Every identifier starts with Kit, so it cannot collide with a fixture's own helpers. The kit reads no variable of the host snippet.
// - Nothing here executes at insertion. The kit text is inserted before the other substitutions, so its BIN, OUT and SPT tokens resolve.
// - Members are addressed by today's production names (src/FuckThisCulling/Engine/**). A missing member throws and names it.
//   Slot identity, query boxes, proof state and deferred hides are not engine fields: the engine holds an EngineCore (_core) whose Registry (RendererRegistry),
//   Boxes (QueryBoxes), Candidates (CandidateTable: desired/waiting/admitted/occludedSamples, the confirmation FIFO and clock, in-frustum counts) and HideQueue
//   (HideQueue: pending hides, external-disable retries, AlreadyDisabledCount) the kit reaches as "_core.Registry" / "_core.Boxes" / "_core.Candidates" /
//   "_core.HideQueue" (KitRegistry, KitBoxes, KitCandidates, KitHideQueue). The slot lifecycle (registration, invalidation, retirement, promotion, the dynamic geometry
//   refresh, the handoff journal, eligibility) is "_core.Lifecycle" (KitLifecycle); the engine keeps no per-slot state of its own (no _entries).
//   Owned hides and their native baselines live in the SuppressionLedger ("_core.Ledger", KitLedger); its only writer is the private _writer field of
//   RendererSuppression ("_core.Suppression", KitSuppression, KitLedgerWriter). KitHide/KitRestore/KitSeedStartup drive its Hide/Restore/SeedStartupVisibility. The
//   off-screen behind component is "_core.Behind" (KitBehind). Swap the PC gate in every holder with KitUseGate; set a delta cache with KitSetDeltaCache.
//   Slots the PC gate holds hidden live in the GateHoldTable ("_core.GateHolds", KitGateHolds; IsHeld/HeldCount); its only writer belongs to the GateHoldTracker
//   ("_core.GateHoldTracker", KitGateTracker): the gate's IPcGateHoldObserver (KitGateObserver, KitGateDetailHidden/Drawable, KitGateAllDetailsDrawable, KitGateHeldCount).
//   The extracted PC components are reached as "_core.DisabledLods" (KitDisabledLods), "_core.Shadows" (KitShadows), "_core.PcFollow" (KitPcFollow; KitSetPcFollowBudget
//   replaces it with a different per-consume budget) and "_core.TinyHoleStability" (KitTinyHole). The engine keeps only glue for them.
//   Held-mask bits live in HeldMask ("_core.HeldMask", KitHeldMask: KitHeldWord/KitHeldBit/KitHeldDirty); audit membership, the fast/cold lanes and the per-slot
//   cold-recovery state live in AuditLanes ("_core.AuditLanes", KitAuditLanes: KitAudited, KitLaneOf, KitColdRemaining, KitColdWake, KitColdNode, KitColdSchedule).
//   The hide scheduler ("_core.Scheduler", KitScheduler: frame budgets, retry cursor, warm-up, enqueue generation), the admission policy ("_core.Confirmation",
//   KitConfirmation: desired/waiting marks, confirmation drain, requeue flags, classification reset) and the result consumer ("_core.Consumer", KitConsumer: decode and
//   apply, stale/expiry rules, end-of-pump, consume timings) are reached the same way. KitConsume/KitPump/KitConsumeFns call the consumer with the engine's
//   ConsumeContext and RetainedSample copies (KitConsumeContext, KitSampleOf); KitSetGeneration sets the one packet generation (PacketGuards); KitNewFrame opens
//   a fresh hide-budget frame.
//   Concept accessors (KitOwned, KitHide, ...) are the only place a fixture's snippet should name an engine member.
// - KitGet/KitSet take dotted paths ("StableQueries.Value", "Mode"). Each segment is a field or property, instance or static, public or
//   private, found on the type or any base type. A System.Type target addresses that type's static members.
// - KitSet converts numbers/enums/strings to the target member type (so KitSet(entry,"kind",1) sets a byte). A "Value" path goes through
//   ConfigEntry's setter and is clamped by its AcceptableValueRange; use "<Setting>._typedValue" to write an unclamped value.
// - Settings and host:
//   * KitSettings returns a PluginSettings bound by PluginSettings.Bind(new ConfigFile(...), null, null, null): real defaults, no drawers, no
//     side effects. Overrides address entries by PluginSettings property name (legacy Plugin private names are not accepted).
//   * KitHost returns a TestHost (the fixture IEngineHost in Engine/TestHost.cs). engineLive becomes its EngineLiveProbe and is
//     re-evaluated on every EngineLive read. Mode/DebugVisible are plain settable properties; Report* calls are recorded on it.
//   * KitEngine constructs a real VisibilityEngine through its production constructor (host, settings, a null actor-mask shader resolver, a fixture camera, no compute shader, gate). The engine
//     builds _core, the OpticView, the QueryPipeline, the consume entry and the handoff steps itself and binds the gate's hold observer (KitBindGateObserver rebinds it). The fixture camera only
//     satisfies the constructor's validation (a D3D11 Editor device with compute and async readback, and a perspective deferred camera): the kit destroys it right after construction and clears the
//     engine's _camera and the pipeline layout (0x0, mask -1), so a CPU fixture sees no gameplay camera until it sets one. The kit then clears _preparing and the disabled-LOD controller's
//     _topologyPreparing, binds the packet guards to a KitGuardRing ring, opens and seals the registry at the requested capacity (KitOpenRegistry), creates the delta cache (KitSetDeltaCache) and the
//     held-mask words, and captures the shadow policy (host.Mode, false). The actor-mask resolver stays null, which the engine treats like a missing shader (IgnoreActors fails open). gate null
//     creates a default PcGeometryGate.
//   * KitInjectEntry/KitAddCandidate register through the registry; KitKind/KitVersion/KitRetired/KitRenderer/KitEligible/KitIncarnation read through it. KitBox(engine, slot),
//     KitSetBox, KitBoxType(assembly) address the QueryBoxes+Box struct.
//   * KitRaidState/KitBundleAssets/KitStartupTimeline build the preparation-only collaborators; KitPreparation builds a top-level StartupPreparation from
//     them plus a KitHost, KitSettings and a gate through its production constructor.
// - GPU-producer parts: KitPart(engine, typeName) returns the object that owns a member of the query pipeline, packet guards, optic view, actor mask, decal policy, near-occluder
//   ignore, near zone or detail pixel space (KitPipeline, KitGuards, KitOptic, KitActorMask, KitDecalPolicy, KitNearIgnore, KitNearZone, KitDetailPixels). It searches the instance
//   fields of the engine, then of the object in "_core", then of the object in the engine field whose type is QueryPipeline, matching FieldType.Name; when no field matches it returns
//   the engine itself (the aac2d6a layout), so one snippet runs against both DLLs and nothing is cached per assembly. Static members
//   are addressed through KitPartType(assembly, typeName). The packet slot type is KitQuerySlotType/KitNewQuerySlot; per-slot guard data is KitPacketInvalidated, KitPacketVersions,
//   KitPacketVersionValid, KitPacketCoverageRecorded (KitSet... writers), KitSnapshotCoverage, KitValidateCoverageResult and KitInvalidatePackets (the PacketGuards part, addressed by the slot's
//   ring position; the aac2d6a layout keeps the same data on the slot and the calls on the engine); the packet generation is KitGeneration (KitSetGeneration writes it); a slot readback is KitReadback.
// - KitPacket sets generation to KitGeneration(engine). Callers store the packet (the pipeline's _slots / the engine's _retained) as their fixture requires.
// - Owner lookup: every kit-internal access to a VisibilityEngine member that is not the root's external API (RestoreAll, Dispose, Invalid, Frozen, TraceActive, the camera callbacks and the root fields _core, _pipeline, _pc, _host, _settings, _camera,
//   _disposed, _invalid, _preparing, _retained, _deltaCache, ...) goes through KitOwner(engine, member), which names no owner: it returns the first object that declares the member (the engine, then the _core components, then the query pipeline
//   and its components, then the other engine-held Engine objects). KitGetAny/KitSetAny/KitCallAny are KitGet/KitSet/KitCall on that owner, KitStaticOwner finds the type of a static member, KitOwnerAccess/KitOwnerMethod compile against the resolved
//   owner. A member moving between the engine and its components therefore needs no fixture or kit edit; fixtures reach non-API engine members only through these (see "Owner lookup"). The exception is a member whose name a core component
//   declares too (Stale: ResultConsumer, RestoreTriggers): KitOwner would pick the component, so KitStale addresses the consume entry.
const BindingFlags KitAll = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
const BindingFlags KitInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
const BindingFlags KitNested = BindingFlags.Public | BindingFlags.NonPublic;
// The ring size a kit engine binds its PacketGuards to, and the next ring position a fixture packet takes (KitNewQuerySlot). Production binds the three-slot ring; fixtures hold more live packets than that.
const int KitGuardRing = 64;
int KitNextPacketIndex = 0;
// KitOwner's resolved field path per (engine Type, member); the path is followed per engine instance and re-validated, never cached across assemblies by name (the key holds the Type).
var KitOwnerPaths = new Dictionary<(Type, string), FieldInfo[]>();

// ---- Reflection primitives -------------------------------------------------------------------------------------------------------

object KitEmpty(Type type) => System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);

MemberInfo KitMember(Type type, string name)
{
    for (var t = type; t != null; t = t.BaseType)
    {
        var field = t.GetField(name, KitAll);
        if (field != null)
            return field;
        var property = t.GetProperty(name, KitAll);
        if (property != null)
            return property;
    }
    return null;
}

object KitConvert(Type target, object value)
{
    if (target.IsByRef)
        target = target.GetElementType();
    if (value == null || target.IsInstanceOfType(value))
        return value;
    var underlying = Nullable.GetUnderlyingType(target) ?? target;
    if (underlying.IsEnum)
        return value is string text ? Enum.Parse(underlying, text) : Enum.ToObject(underlying, value);
    return Convert.ChangeType(value, underlying);
}

object KitRead(object target, string name)
{
    var type = target as Type ?? target.GetType();
    var member = KitMember(type, name) ?? throw new MissingMemberException(type.FullName, name);
    if (member is FieldInfo field)
        return field.IsLiteral ? field.GetRawConstantValue() : field.GetValue(target);
    var getter = ((PropertyInfo)member).GetGetMethod(true) ?? throw new MissingMethodException(type.FullName, "get_" + name);
    try
    {
        return getter.Invoke(getter.IsStatic ? null : target, null);
    }
    catch (TargetInvocationException ex)
    {
        throw new Exception("Kit: getter " + type.Name + "." + name + " failed: " + (ex.InnerException ?? ex).Message, ex.InnerException ?? ex);
    }
}

void KitWrite(object target, string name, object value)
{
    var type = target as Type ?? target.GetType();
    var member = KitMember(type, name) ?? throw new MissingMemberException(type.FullName, name);
    if (member is FieldInfo field)
    {
        field.SetValue(target, KitConvert(field.FieldType, value));
        return;
    }
    var property = (PropertyInfo)member;
    var setter = property.GetSetMethod(true);
    if (setter == null)
    {
        // Get-only auto property: its compiler-generated backing field is the only writable storage.
        var backing = KitMember(type, "<" + name + ">k__BackingField") as FieldInfo ?? throw new MissingFieldException(type.FullName, "<" + name + ">k__BackingField");
        backing.SetValue(target, KitConvert(backing.FieldType, value));
        return;
    }
    try
    {
        setter.Invoke(setter.IsStatic ? null : target, new[] { KitConvert(property.PropertyType, value) });
    }
    catch (TargetInvocationException ex)
    {
        throw new Exception("Kit: setter " + type.Name + "." + name + " failed: " + (ex.InnerException ?? ex).Message, ex.InnerException ?? ex);
    }
}

object KitGet(object target, string path)
{
    var current = target;
    foreach (var part in path.Split('.'))
    {
        if (current == null)
            throw new NullReferenceException("Kit: null before '" + part + "' in path '" + path + "'");
        current = KitRead(current, part);
    }
    return current;
}

void KitSet(object target, string path, object value)
{
    var parts = path.Split('.');
    var current = target;
    for (int i = 0; i < parts.Length - 1; i++)
    {
        if (current == null)
            throw new NullReferenceException("Kit: null before '" + parts[i] + "' in path '" + path + "'");
        current = KitRead(current, parts[i]);
    }
    if (current == null)
        throw new NullReferenceException("Kit: null target for '" + parts[parts.Length - 1] + "' in path '" + path + "'");
    KitWrite(current, parts[parts.Length - 1], value);
}

object KitStatic(Type type, string path) => KitGet(type, path);

bool KitFits(Type parameter, object argument, bool lenient)
{
    if (parameter.IsByRef)
        parameter = parameter.GetElementType();
    if (argument == null)
        return !parameter.IsValueType || Nullable.GetUnderlyingType(parameter) != null;
    if (parameter.IsInstanceOfType(argument))
        return true;
    return lenient && argument is IConvertible && (parameter.IsPrimitive || parameter.IsEnum);
}

object KitCall(object target, string name, params object[] args)
{
    args = args ?? new object[0];
    var type = target as Type ?? target.GetType();
    for (int pass = 0; pass < 2; pass++)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            MethodInfo match = null;
            foreach (var candidate in t.GetMethods(KitAll))
            {
                if (candidate.Name != name || candidate.IsGenericMethodDefinition)
                    continue;
                var parameters = candidate.GetParameters();
                if (parameters.Length != args.Length)
                    continue;
                bool fits = true;
                for (int i = 0; i < parameters.Length && fits; i++)
                    fits = KitFits(parameters[i].ParameterType, args[i], pass == 1);
                if (!fits)
                    continue;
                if (match != null)
                    throw new AmbiguousMatchException("Kit: ambiguous call " + type.Name + "." + name + " with " + args.Length + " argument(s)");
                match = candidate;
            }
            if (match == null)
                continue;
            var converted = new object[args.Length];
            var matched = match.GetParameters();
            for (int i = 0; i < args.Length; i++)
                converted[i] = KitConvert(matched[i].ParameterType, args[i]);
            try
            {
                return match.Invoke(match.IsStatic ? null : target, converted);
            }
            catch (TargetInvocationException ex)
            {
                throw new Exception("Kit: call " + type.Name + "." + name + " failed: " + (ex.InnerException ?? ex).Message, ex.InnerException ?? ex);
            }
        }
    }
    throw new MissingMethodException(type.FullName, name + "(" + string.Join(", ", args.Select(a => a == null ? "null" : a.GetType().Name).ToArray()) + ")");
}

// Instance of a private nested type of the owner (an engine instance or the engine Type), e.g. "Slot". Query boxes are QueryBoxes+Box (KitBoxType).
object KitNew(object owner, string nestedName)
{
    var type = owner as Type ?? owner.GetType();
    var nested = type.GetNestedType(nestedName, KitNested) ?? throw new MissingMemberException(type.FullName, nestedName);
    return Activator.CreateInstance(nested, true);
}

// ---- Settings, host, engine ------------------------------------------------------------------------------------------------------

object KitModeValue(Assembly assembly, object mode)
{
    var modeType = assembly.GetType("FuckThisCulling.TestMode", true);
    if (mode == null)
        throw new ArgumentNullException("mode");
    if (mode is string name)
        return Enum.Parse(modeType, name);
    if (mode.GetType() == modeType)
        return mode;
    return Enum.ToObject(modeType, Convert.ToInt32(mode));
}

// Real PluginSettings bound into a ConfigFile that never saves, with no status/actions drawers. Overrides address entries by
// PluginSettings property name and set Value; a value the entry's range clamps away (HideBudget 0, for example) is written to
// _typedValue instead so the fixture keeps the state it asked for.
object KitSettings(Assembly assembly, params (string name, object value)[] overrides)
{
    var bep = Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
    Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
    // The Editor has no BepInEx preloader: initialize paths before ConfigFile's static CoreConfig (as LoadMeasurementPlugin does).
    var setPaths = bep.GetType("BepInEx.Paths", true).GetMethod("SetExecutablePath", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new MissingMethodException("BepInEx.Paths", "SetExecutablePath");
    setPaths.Invoke(null, new object[] { "@@SPT@@/EscapeFromTarkov.exe", "@@OUT@@/kit/BepInEx", null, null });
    var configType = bep.GetType("BepInEx.Configuration.ConfigFile", true);
    var config = Activator.CreateInstance(configType, new object[] { "@@OUT@@/kit-" + Guid.NewGuid().ToString("N") + ".cfg", false, null });
    KitSet(config, "SaveOnConfigSet", false);
    var settingsType = assembly.GetType("FuckThisCulling.PluginSettings", true);
    var bind = settingsType.GetMethods(KitAll).FirstOrDefault(m => m.Name == "Bind" && m.IsStatic && !m.IsGenericMethodDefinition && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == configType)
        ?? throw new MissingMethodException(settingsType.FullName, "Bind(ConfigFile, Action<ConfigEntryBase>, Action<ConfigEntryBase>, Action<ConfigEntryBase>)");
    var settings = KitApiInvoke(bind, null, new object[] { config, null, null, null });
    foreach (var (name, value) in overrides)
    {
        var entry = KitSettingEntry(settings, name);
        var valueType = entry.GetType().GetGenericArguments()[0];
        var wanted = KitConvert(valueType, value);
        KitSet(entry, "Value", wanted);
        if (!Equals(KitGet(entry, "Value"), wanted))
            KitSet(entry, "_typedValue", wanted);
    }
    return settings;
}

// A fixture IEngineHost (TestHost). engineLive is its EngineLiveProbe, re-evaluated on every EngineLive read; null reads as false.
object KitHost(Assembly assembly, Func<bool> engineLive, object mode)
{
    var host = Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.TestHost", true), true);
    KitSet(host, "EngineLiveProbe", engineLive);
    KitSet(host, "Mode", KitModeValue(assembly, mode));
    return host;
}

// RaidState whose tracked world is always null: TryLiveRaid/RaidReady report no raid, so no fixture reaches a live GameWorld.
object KitRaidState(Assembly assembly)
{
    var type = assembly.GetType("FuckThisCulling.RaidState", true);
    var ctor = type.GetConstructors(KitInstance).FirstOrDefault(c => c.GetParameters().Length == 1 && c.GetParameters()[0].ParameterType.IsGenericType)
        ?? throw new MissingMethodException(type.FullName, ".ctor(Func<GameWorld>)");
    var trackedWorld = ctor.GetParameters()[0].ParameterType;
    var untracked = System.Linq.Expressions.Expression.Lambda(trackedWorld, System.Linq.Expressions.Expression.Constant(null, trackedWorld.GetGenericArguments()[0])).Compile();
    return ctor.Invoke(new object[] { untracked });
}

// A preparation-only plugin-layer part (BundleAssets, StartupTimeline): its parameterless constructor, else the uninitialized object. The fixtures
// never reach the shader bundle or the startup log through it.
object KitPluginPart(Assembly assembly, string name)
{
    var type = assembly.GetType("FuckThisCulling." + name, true);
    var ctor = type.GetConstructor(KitInstance, null, Type.EmptyTypes, null);
    return ctor != null ? ctor.Invoke(null) : KitEmpty(type);
}

object KitBundleAssets(Assembly assembly) => KitPluginPart(assembly, "BundleAssets");

object KitStartupTimeline(Assembly assembly) => KitPluginPart(assembly, "StartupTimeline");

// A StartupPreparation built through its production constructor (host, settings, raid, assets, timeline, gate) with kit raid/assets/timeline parts.
// host is a KitHost (a null host is the map-only preparation: Activator.CreateInstance(preparationType, true) with the parameterless constructor). gate may be null.
object KitPreparation(Assembly assembly, object host, object settings, object gate)
{
    var type = assembly.GetType("FuckThisCulling.Engine.StartupPreparation", true);
    var ctor = type.GetConstructors(KitInstance).FirstOrDefault(c => c.GetParameters().Length == 6)
        ?? throw new MissingMethodException(type.FullName, ".ctor(IEngineHost, PluginSettings, RaidState, BundleAssets, StartupTimeline, PcGeometryGate)");
    return ctor.Invoke(new[] { host ?? throw new ArgumentNullException("host"), settings ?? throw new ArgumentNullException("settings"), KitRaidState(assembly), KitBundleAssets(assembly), KitStartupTimeline(assembly), gate });
}

// A VisibilityEngine built through its production constructor, then put in the state the CPU fixtures expect: no gameplay camera, not preparing, the disabled-LOD topology not preparing, the packet
// guards bound to a KitGuardRing ring, the registry opened and sealed at capacity (KitOpenRegistry), a delta cache and the held-mask words (two bits per lane: bit 0 held, bit 1 hidden; HeldMask.Sync
// keeps them, the GPU upload is not exercised). The constructor creates no GPU resources: the pipeline gets no compute shader and the CPU fixtures never record.
object KitEngine(Assembly assembly, int capacity, object settings, object host, object gate)
{
    settings = settings ?? throw new ArgumentNullException("settings");
    host = host ?? KitHost(assembly, null, 0);
    var engineType = assembly.GetType("FuckThisCulling.Engine.VisibilityEngine", true);
    var constructor = engineType.GetConstructors(KitInstance).Single();
    gate = gate ?? Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate", true), true);
    object engine;
    // The constructor validates the camera (perspective, deferred) and reads its layout; it keeps the reference, which is cleared below.
    var cameraObject = new GameObject("FuckThisCulling kit camera");
    try
    {
        var camera = cameraObject.AddComponent<Camera>();
        camera.enabled = false;
        camera.renderingPath = RenderingPath.DeferredShading;
        try
        {
            engine = constructor.Invoke(new object[] { host, settings, null, camera, null, gate });
        }
        catch (TargetInvocationException ex)
        {
            throw new Exception("Kit: VisibilityEngine constructor failed: " + (ex.InnerException ?? ex).Message, ex.InnerException ?? ex);
        }
    }
    finally
    {
        UnityEngine.Object.DestroyImmediate(cameraObject);
    }
    KitSet(engine, "_camera", null);
    KitCall(KitPipeline(engine), "SetLayout", 0, 0, -1);
    KitSet(engine, "_preparing", false);
    // The controller's shadow topology starts "preparing" like production; the CPU fixtures run with resolution and shadow writes live. Fixtures that need the preparing phase
    // call KitCall(KitDisabledLods(engine), "BeginShadowTopology").
    KitSet(KitDisabledLods(engine), "_topologyPreparing", false);
    KitCall(KitGuardsPart(engine), "Bind", KitGuardRing);
    KitSetGeneration(engine, 1);
    KitOpenRegistry(engine, capacity);
    KitSetDeltaCache(engine, Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache", true), KitInstance, null, new object[] { capacity }, null));
    KitSet(KitHeldMask(engine), "_bits", new uint[(capacity + 15) / 16]);
    KitClearHeldDirty(engine);
    KitCall(KitShadows(engine), "CaptureShadowPolicy", KitGet(host, "Mode"), false);
    return engine;
}

object KitHostOf(object engine) => KitGet(engine, "_host");

object KitSettingsOf(object engine) => KitGet(engine, "_settings");

object KitGate(object engine) => KitGet(engine, "_pc");

// Swaps the PC gate in every holder: the engine's _pc and the private gate of the disabled-LOD membership (_pc), the shadow policy, the follow lanes, the
// gate-hold tracker, the behind component, the suppression, the result consumer, the slot lifecycle (_gate) and the root's handoff steps (_pc). The core captures the gate at construction, so a fixture that replaces it uses this.
void KitUseGate(object engine, object gate)
{
    KitSet(engine, "_pc", gate);
    KitSet(KitLodMembership(engine), "_pc", gate);
    KitSet(KitShadows(engine), "_gate", gate);
    KitSet(KitPcFollow(engine), "_gate", gate);
    KitSet(KitGateTracker(engine), "_gate", gate);
    KitSet(KitBehind(engine), "_gate", gate);
    KitSet(KitSuppression(engine), "_gate", gate);
    KitSet(KitFollowLanes(engine), "_gate", gate);
    KitSet(KitLifecycle(engine), "_gate", gate);
    if (KitMember(engine.GetType(), "_handoff") is FieldInfo handoffField && handoffField.GetValue(engine) is object handoff)
        KitSet(handoff, "_pc", gate);
}

// ---- Registry --------------------------------------------------------------------------------------------------------------------
// The engine's slot identity lives in EngineCore.Registry (RendererRegistry) and its query boxes in EngineCore.Boxes (QueryBoxes); the engine keeps no per-slot state
// of its own. Registry/Boxes members are called through KitCall/KitGet (KitCall passes a boxed value
// for an `in`/`ref` parameter); only the `out` ones (TryGetSlot, see KitSlotOf) are reflected directly.

// The slot's registration serial (Registry.Incarnation): unique per Admit, so it tells a slot's current registration from a replacement after retirement and reuse.
int KitIncarnation(object engine, int slot) => (int)KitCall(KitRegistry(engine), "Incarnation", slot);

// The slot lifecycle (registration, invalidation, retirement, promotion, owner mutations, the dynamic geometry refresh, the handoff journal, eligibility).
object KitLifecycle(object engine) => KitGet(engine, "_core.Lifecycle");

object KitRegistry(object engine) => KitGet(engine, "_core.Registry");

object KitBoxes(object engine) => KitGet(engine, "_core.Boxes");

object KitCandidates(object engine) => KitGet(engine, "_core.Candidates");
object KitHideQueue(object engine) => KitGet(engine, "_core.HideQueue");
object KitLedger(object engine) => KitGet(engine, "_core.Ledger");
object KitGateHolds(object engine) => KitGet(engine, "_core.GateHolds");
object KitHeldMask(object engine) => KitGet(engine, "_core.HeldMask");
object KitAuditLanes(object engine) => KitGet(engine, "_core.AuditLanes");
// The coverage audit (static sweep, background and cold-recovery audit, its frame counters): EngineCore.Audit. Its private state (_coverageAuditMs, _unownedRefreshes,
// _coldRecoveryFrameVisits, _refreshCursor, _auditCursor, _nextAudit, _coldRecoveryMetricsFrame) is reflected on it; the slot lifecycle it drives is KitLifecycle.
object KitAudit(object engine) => KitGet(engine, "_core.Audit");
// The extracted PC components of the core: the disabled-LOD controller (group links, dwell queue, audit, catch-up), the shadow controller (shadow LODs, sibling
// proxies, per-slot groups, ShadowLodWrites), the uncertain-follow lanes and the tiny-hole view-change detector. Private state is reflected on the component
// (KitGet(KitLodResolver(e), "_groups"), KitGet(KitPcFollow(e), "_overflow"), ...). The disabled-LOD controller builds four parts: KitLodMembership (per-slot links "_slotGroups",
// the gate "_pc"), KitLodResolver (tracked "_groups"), KitLodSwitch (dwell "_queue"/"_queueHead", "_active", "_budgetFrame", Audit) and the census; the controller keeps the topology phase and catch-up.
object KitDisabledLods(object engine) => KitGet(engine, "_core.DisabledLods");
object KitLodMembership(object engine) => KitGet(KitDisabledLods(engine), "_membership");
object KitLodResolver(object engine) => KitGet(KitDisabledLods(engine), "_resolver");
object KitLodSwitch(object engine) => KitGet(KitDisabledLods(engine), "_switch");
object KitShadows(object engine) => KitGet(engine, "_core.Shadows");
object KitPcFollow(object engine) => KitGet(engine, "_core.PcFollow");
object KitTinyHole(object engine) => KitGet(engine, "_core.TinyHoleStability");
// The hide/restore transitions and startup claims (RendererSuppression) and the off-screen behind component (BehindHides). The ledger's only writer is the
// private "_writer" field of the Suppression (KitLedgerWriter); a fixture that seeds ledger state goes through it.
object KitSuppression(object engine) => KitGet(engine, "_core.Suppression");
object KitBehind(object engine) => KitGet(engine, "_core.Behind");
// The hide scheduler, the admission policy and the result consumer (EngineCore.Scheduler/Confirmation/Consumer). Private state is reflected on the component
// (KitGet(KitScheduler(e), "_hideAttempts"), KitSet(KitConfirmation(e), "_classificationInvalid", true)). The consumer's flow flags (_applied, _holdNewOcclusion,
// _lastConsumed) stay on it; its parts hold the rest: the decoder (_lastDecodedToken, EnsureClassificationCache), the lane classifier (_applyQueue), the follow-lane
// handler (_gate, _pcFollow), the suppression pump (PumpSuppressionOnly, ApplyDisabledLods, StepDisabledLodCatchup) and the restore triggers (_expiryFrame,
// ExpireHeldVisibility, Stale).
object KitScheduler(object engine) => KitGet(engine, "_core.Scheduler");
object KitConfirmation(object engine) => KitGet(engine, "_core.Confirmation");
object KitConsumer(object engine) => KitGet(engine, "_core.Consumer");
object KitDecoder(object engine) => KitGet(KitConsumer(engine), "_decoder");
object KitLaneClassifier(object engine) => KitGet(KitConsumer(engine), "_lanes");
object KitFollowLanes(object engine) => KitGet(KitConsumer(engine), "_follow");
object KitSuppressionPump(object engine) => KitGet(KitConsumer(engine), "_pump");
object KitRestoreTriggers(object engine) => KitGet(KitConsumer(engine), "_triggers");
// The pump's entry points take whether new occlusion is held (the consumer's _holdNewOcclusion) as an argument.
void KitPumpOnly(object engine, object context) => KitCall(KitSuppressionPump(engine), "PumpSuppressionOnly", context, KitGet(KitConsumer(engine), "_holdNewOcclusion"));
void KitApplyDisabledLods(object engine, object context) => KitCall(KitSuppressionPump(engine), "ApplyDisabledLods", context, KitGet(KitConsumer(engine), "_holdNewOcclusion"));
void KitStepDisabledLodCatchup(object engine, object context) => KitCall(KitSuppressionPump(engine), "StepDisabledLodCatchup", context);
object KitLedgerWriter(object engine) => KitGet(KitSuppression(engine), "_writer");

// ---- GPU-producer parts ----------------------------------------------------------------------------------------------------------
// The query pipeline, packet guards, optic view, actor mask and the other GPU-producer components own members the engine used to hold. KitPart resolves the owner of such a
// member from the engine's instance fields (any visibility, base types included): the engine, then the object in "_core", then the object in the engine field of type
// QueryPipeline, matching FieldType.Name. No match returns the engine, which owns the member in the aac2d6a layout. Nothing is cached, so two DLLs can share a domain.

// The first instance field of the type whose field type is called typeName, null when there is none.
FieldInfo KitPartField(Type type, string typeName)
{
    for (var t = type; t != null; t = t.BaseType)
        foreach (var field in t.GetFields(KitInstance | BindingFlags.DeclaredOnly))
            if (field.FieldType.Name == typeName)
                return field;
    return null;
}

// The object that owns the typeName member group: a field of the engine, of its _core or of its QueryPipeline; the engine itself when none matches.
object KitPart(object engine, string typeName)
{
    var engineType = engine.GetType();
    var own = KitPartField(engineType, typeName);
    if (own != null)
        return own.GetValue(engine);
    var core = (KitMember(engineType, "_core") as FieldInfo)?.GetValue(engine);
    if (core != null)
    {
        var inCore = KitPartField(core.GetType(), typeName);
        if (inCore != null)
            return inCore.GetValue(core);
    }
    for (var t = engineType; t != null; t = t.BaseType)
        foreach (var field in t.GetFields(KitInstance | BindingFlags.DeclaredOnly))
        {
            if (field.FieldType.Name != "QueryPipeline")
                continue;
            var pipeline = field.GetValue(engine);
            var inPipeline = pipeline == null ? null : KitPartField(pipeline.GetType(), typeName);
            if (inPipeline != null)
                return inPipeline.GetValue(pipeline);
        }
    return engine;
}

// The owner of a static member group (TryNearIgnore, DepthProjectionTerms, StableQueryProjection, ResolveDetailDisplaySize, TryPacketRaw): the FuckThisCulling.Engine type, else the engine.
Type KitPartType(Assembly assembly, string typeName) =>
    assembly.GetType("FuckThisCulling.Engine." + typeName) ?? assembly.GetType("FuckThisCulling.Engine.VisibilityEngine", true);

object KitPipeline(object engine) => KitPart(engine, "QueryPipeline");
object KitGuards(object engine) => KitPart(engine, "PacketGuards");
object KitOptic(object engine) => KitPart(engine, "OpticView");
object KitActorMask(object engine) => KitPart(engine, "ActorMask");
object KitDecalPolicy(object engine) => KitPart(engine, "DecalPolicy");
object KitNearIgnore(object engine) => KitPart(engine, "NearOccluderIgnore");
object KitNearZone(object engine) => KitPart(engine, "NearZone");
object KitDetailPixels(object engine) => KitPart(engine, "DetailPixelSpace");

// The query-slot (packet) type: Engine.QuerySlot, else the aac2d6a engine's private nested Slot.
Type KitQuerySlotType(Assembly assembly) =>
    assembly.GetType("FuckThisCulling.Engine.QuerySlot") ?? assembly.GetType("FuckThisCulling.Engine.VisibilityEngine+Slot", true);

// The PacketGuards of an engine whose layout has them; null for the aac2d6a layout, which keeps the guard data on the slot and the guard calls on the engine.
object KitGuardsPart(object engine)
{
    var guards = KitGuards(engine);
    return guards.GetType().Name == "PacketGuards" ? guards : null;
}

// A fixture packet is not in the production ring, so it takes the next of the guards' KitGuardRing positions and starts with no guard state, as a fresh slot had its own. A guards part that is not bound
// to a ring, and the aac2d6a layout, keep every packet at its default position.
object KitNewQuerySlot(object engine)
{
    var slot = Activator.CreateInstance(KitQuerySlotType(engine.GetType().Assembly), true);
    var guards = KitGuardsPart(engine);
    var recorded = guards == null ? null : (bool[])KitGet(guards, "_coverageRecorded");
    if (recorded == null)
        return slot;
    int index = KitNextPacketIndex++ % recorded.Length;
    KitSet(slot, "index", index);
    recorded[index] = false;
    ((bool[])KitGet(guards, "_versionSnapshotValid"))[index] = false;
    ((int[][])KitGet(guards, "_entryVersions"))[index] = null;
    ((HashSet<int>[])KitGet(guards, "_invalidatedEntries"))[index].Clear();
    return slot;
}

// The guard cell of a packet: the packet's position in one of the guards' per-slot arrays.
object KitGuardCell(object engine, object slot, string array) => ((Array)KitGet(KitGuardsPart(engine), array)).GetValue((int)KitGet(slot, "index"));
void KitSetGuardCell(object engine, object slot, string array, object value) => ((Array)KitGet(KitGuardsPart(engine), array)).SetValue(value, (int)KitGet(slot, "index"));

// Per-ring-slot packet guard data: the PacketGuards' cells, or the slot's own fields of the same name in the aac2d6a layout.
HashSet<int> KitPacketInvalidated(object engine, object slot) =>
    (HashSet<int>)(KitGuardsPart(engine) == null ? KitGet(slot, "invalidatedEntries") : KitGuardCell(engine, slot, "_invalidatedEntries"));
object KitPacketVersions(object engine, object slot) => KitGuardsPart(engine) == null ? KitGet(slot, "entryVersions") : KitGuardCell(engine, slot, "_entryVersions");
void KitSetPacketVersions(object engine, object slot, object value)
{
    if (KitGuardsPart(engine) == null)
        KitSet(slot, "entryVersions", value);
    else
        KitSetGuardCell(engine, slot, "_entryVersions", value);
}
bool KitPacketVersionValid(object engine, object slot) => (bool)(KitGuardsPart(engine) == null ? KitGet(slot, "versionSnapshotValid") : KitGuardCell(engine, slot, "_versionSnapshotValid"));
void KitSetPacketVersionValid(object engine, object slot, bool value)
{
    if (KitGuardsPart(engine) == null)
        KitSet(slot, "versionSnapshotValid", value);
    else
        KitSetGuardCell(engine, slot, "_versionSnapshotValid", value);
}
bool KitPacketCoverageRecorded(object engine, object slot) => (bool)(KitGuardsPart(engine) == null ? KitGet(slot, "coverageRecorded") : KitGuardCell(engine, slot, "_coverageRecorded"));
void KitSetPacketCoverageRecorded(object engine, object slot, bool value)
{
    if (KitGuardsPart(engine) == null)
        KitSet(slot, "coverageRecorded", value);
    else
        KitSetGuardCell(engine, slot, "_coverageRecorded", value);
}
// The guards take the ring position (and, for a snapshot, whether a churn trace is armed, which is what the engine passes) instead of the slot.
void KitSnapshotCoverage(object engine, object slot)
{
    var guards = KitGuardsPart(engine);
    if (guards == null)
        KitCall(KitGuards(engine), "SnapshotCoverage", slot);
    else
        KitCall(guards, "Snapshot", KitGet(slot, "index"), KitGetAny(engine, "_trace") != null);
}
object KitValidateCoverageResult(object engine, object slot)
{
    var guards = KitGuardsPart(engine);
    return guards == null ? KitCall(KitGuards(engine), "ValidateCoverageResult", slot) : KitCall(guards, "Validate", KitGet(slot, "index"), KitGet(slot, "data"));
}
void KitInvalidatePackets(object engine, int slot) => KitCall(KitGuards(engine), KitGuardsPart(engine) == null ? "InvalidateCoveragePackets" : "Invalidate", slot);
// The packet generation; KitSetGeneration is its only writer.
int KitGeneration(object engine) => (int)KitGet(KitGuards(engine), "_generation");

// Hands a ring slot's readback request to the pipeline's Read.
void KitReadback(object engine, object slot, object request) => KitCall(KitPipeline(engine), "Read", slot, request);

// Replaces EngineCore.PcFollow with lanes of a non-default per-consume budget (the production constructor, (gate, registry, perConsume)) sized to the current lanes'
// capacity, as the former pcFollowPerConsumeOverride did; returns the new lanes. The consumer's follow-lane handler, lane classifier and decoder hold the lanes too (their _pcFollow) and are re-pointed. The budget is armed
// by the next BeginConsume (KitCall(KitPcFollow(e), "BeginConsume")).
object KitSetPcFollowBudget(object engine, int perConsume)
{
    var old = KitPcFollow(engine);
    var lanes = Activator.CreateInstance(old.GetType(), KitInstance, null, new object[] { KitGet(old, "_gate"), KitRegistry(engine), perConsume }, null);
    KitCall(lanes, "Allocate", ((bool[])KitGet(old, "_follow")).Length);
    KitSet(KitGet(engine, "_core"), "PcFollow", lanes);
    KitSet(KitFollowLanes(engine), "_pcFollow", lanes);
    KitSet(KitLaneClassifier(engine), "_pcFollow", lanes);
    KitSet(KitDecoder(engine), "_pcFollow", lanes);
    return lanes;
}

// ---- Owner lookup ----------------------------------------------------------------------------------------------------------------
// KitOwner resolves, by member name, the object that declares a field, property or method of the engine's non-API surface. A fixture or kit helper that reads, writes or calls such a member
// uses KitGetAny/KitSetAny/KitCallAny (or KitOwner for the object itself), so a later move of the member to a component changes nothing here. The root's external API stays addressed on the engine.

// True when the type or a base type declares an instance or static field, property or method of that name, in any visibility; staticOnly restricts it to static members.
bool KitDeclares(Type type, string member, bool staticOnly)
{
    for (var t = type; t != null && t != typeof(object); t = t.BaseType)
        foreach (var info in t.GetMember(member, KitAll))
        {
            bool isStatic;
            if (info is FieldInfo field)
                isStatic = field.IsStatic;
            else if (info is PropertyInfo property)
                isStatic = (property.GetGetMethod(true) ?? property.GetSetMethod(true))?.IsStatic ?? false;
            else if (info is MethodInfo method)
                isStatic = method.IsStatic;
            else
                continue;
            if (!staticOnly || isStatic)
                return true;
        }
    return false;
}

// The non-null reference-typed instance field values of the object (any visibility, base types included), each with its field.
List<(FieldInfo field, object value)> KitOwnerFields(object owner)
{
    var fields = new List<(FieldInfo field, object value)>();
    for (var t = owner.GetType(); t != null; t = t.BaseType)
        foreach (var field in t.GetFields(KitInstance | BindingFlags.DeclaredOnly))
        {
            if (field.FieldType.IsValueType || field.FieldType.IsPointer)
                continue;
            var value = field.GetValue(owner);
            if (value != null)
                fields.Add((field, value));
        }
    return fields;
}

// The owner candidates in KitOwner's order with the field path that reaches each from the engine, deduplicated by reference: (1) the engine; (2) the object in _core, then the _core field values in
// FuckThisCulling.Engine or FuckThisCulling.PerfectCulling; (3) the QueryPipeline-typed field value, then its field values in those namespaces; (4) every other engine field value that is a class in FuckThisCulling.Engine.
List<(object owner, FieldInfo[] path)> KitOwnerSearch(object engine)
{
    var order = new List<(object owner, FieldInfo[] path)>();
    void Add(object candidate, params FieldInfo[] route)
    {
        foreach (var known in order)
            if (ReferenceEquals(known.owner, candidate))
                return;
        order.Add((candidate, route));
    }
    bool InScope(object value, bool perfectCulling)
    {
        var type = value.GetType();
        return !type.IsValueType && (type.Namespace == "FuckThisCulling.Engine" || perfectCulling && type.Namespace == "FuckThisCulling.PerfectCulling");
    }
    var engineType = engine.GetType();
    Add(engine);
    var coreField = KitMember(engineType, "_core") as FieldInfo;
    var core = coreField?.GetValue(engine);
    if (core != null)
    {
        Add(core, coreField);
        foreach (var (field, value) in KitOwnerFields(core))
            if (InScope(value, true))
                Add(value, coreField, field);
    }
    var pipelineField = KitPartField(engineType, "QueryPipeline");
    var pipeline = pipelineField?.GetValue(engine);
    if (pipeline != null)
    {
        Add(pipeline, pipelineField);
        foreach (var (field, value) in KitOwnerFields(pipeline))
            if (InScope(value, true))
                Add(value, pipelineField, field);
    }
    foreach (var (field, value) in KitOwnerFields(engine))
        if (value.GetType().IsClass && value.GetType().Namespace == "FuckThisCulling.Engine")
            Add(value, field);
    return order;
}

// The first object that declares the instance or static field, property or method named member (any visibility, base types included), searched in KitOwnerSearch's order: the engine itself first,
// so the aac2d6a layout (everything on the engine) resolves to the engine. Throws MissingMemberException naming the member and the searched types when nothing declares it.
object KitOwner(object engine, string member)
{
    if (engine == null)
        throw new ArgumentNullException("engine");
    var engineType = engine.GetType();
    if (KitDeclares(engineType, member, false))
        return engine;
    var key = (engineType, member);
    if (KitOwnerPaths.TryGetValue(key, out var route))
    {
        object cached = engine;
        foreach (var field in route)
            cached = cached == null ? null : field.GetValue(cached);
        if (cached != null && KitDeclares(cached.GetType(), member, false))
            return cached;
    }
    var order = KitOwnerSearch(engine);
    foreach (var candidate in order)
        if (KitDeclares(candidate.owner.GetType(), member, false))
        {
            KitOwnerPaths[key] = candidate.path;
            return candidate.owner;
        }
    throw new MissingMemberException("Kit: no object declares '" + member + "'; searched " + string.Join(", ", order.Select(c => c.owner.GetType().FullName).ToArray()));
}

object KitGetAny(object engine, string member) => KitGet(KitOwner(engine, member), member);

void KitSetAny(object engine, string member, object value) => KitSet(KitOwner(engine, member), member, value);

object KitCallAny(object engine, string method, params object[] args) => KitCall(KitOwner(engine, method), method, args);

// FuckThisCulling.Engine.VisibilityEngine when it declares the static member, else the first FuckThisCulling.Engine.<typeName> of typeNames that does (CensusConfigSha256 and CensusPolicy: "CullingCensus").
Type KitStaticOwner(Assembly assembly, string member, params string[] typeNames)
{
    var engineType = assembly.GetType("FuckThisCulling.Engine.VisibilityEngine", true);
    if (KitDeclares(engineType, member, true))
        return engineType;
    var searched = new List<string> { engineType.FullName };
    foreach (var name in typeNames ?? new string[0])
    {
        var type = assembly.GetType("FuckThisCulling.Engine." + name);
        if (type == null)
            continue;
        if (KitDeclares(type, member, true))
            return type;
        searched.Add(type.FullName);
    }
    throw new MissingMemberException("Kit: no type declares the static '" + member + "'; searched " + string.Join(", ", searched.ToArray()));
}

// The method of that name on the owner or the nearest base type that declares it (any visibility).
MethodInfo KitOwnerMethod(object owner, string name)
{
    var type = owner.GetType();
    for (var t = type; t != null; t = t.BaseType)
    {
        var method = t.GetMethod(name, KitAll);
        if (method != null)
            return method;
    }
    throw new MissingMethodException(type.FullName, name);
}

// An expression reading the field or property from the object KitOwner resolves for it, for compiled readers and seams (the owner is captured as a constant, so it follows the member when it moves).
System.Linq.Expressions.Expression KitOwnerAccess(object engine, string member)
{
    var owner = KitOwner(engine, member);
    var info = KitMember(owner.GetType(), member) ?? throw new MissingMemberException(owner.GetType().FullName, member);
    return System.Linq.Expressions.Expression.MakeMemberAccess(KitApiIsStatic(info) ? null : System.Linq.Expressions.Expression.Constant(owner, info.DeclaringType), info);
}

// ---- Held mask ------------------------------------------------------------------------------------------------------------------
// Two bits per lane (bit 0 held, bit 1 hidden) in word slot>>4, shift 2*(slot&15). The words and the dirty range are HeldMask's private state; the GPU upload
// is not exercised by CPU fixtures, so a kit engine gives the mask words (KitEngine) and never a buffer.

uint KitHeldWord(object engine, int word) => ((uint[])KitGet(KitHeldMask(engine), "_bits"))[word];
bool KitHeldBit(object engine, int slot, int bit) => ((KitHeldWord(engine, slot >> 4) >> ((slot & 15) * 2 + bit)) & 1u) != 0;
// The dirty word range [min, max]; min > max when nothing is dirty.
int[] KitHeldDirty(object engine) => new[] { (int)KitGet(KitHeldMask(engine), "_dirtyMin"), (int)KitGet(KitHeldMask(engine), "_dirtyMax") };
void KitClearHeldDirty(object engine)
{
    KitSet(KitHeldMask(engine), "_dirtyMin", int.MaxValue);
    KitSet(KitHeldMask(engine), "_dirtyMax", -1);
}

// ---- Audit lanes ----------------------------------------------------------------------------------------------------------------
// Audit membership, the fast and cold lanes and the per-slot cold-recovery state live in EngineCore.AuditLanes. Lane records are its private per-slot struct array.

bool KitAudited(object engine, int slot) => (bool)KitCall(KitAuditLanes(engine), "IsAudited", slot);
int KitAuditedCount(object engine) => (int)KitGet(KitAuditLanes(engine), "AuditCount");
string KitLaneOf(object engine, int slot) => KitCall(KitAuditLanes(engine), "LaneOf", slot).ToString();
void KitSyncLane(object engine, int slot) => KitCall(KitAuditLanes(engine), "Sync", slot);
bool KitUnsupportedDriver(object engine, int slot) => (bool)KitCall(KitAuditLanes(engine), "UnsupportedDriver", slot);
byte KitColdRemaining(object engine, int slot) => (byte)KitCall(KitAuditLanes(engine), "ColdRemaining", slot);
void KitSetColdRemaining(object engine, int slot, byte remaining) => KitCall(KitAuditLanes(engine), "SetColdRemaining", slot, remaining);
object KitLaneRecord(object engine, int slot) => ((Array)KitGet(KitAuditLanes(engine), "_lanes")).GetValue(slot);
bool KitColdWake(object engine, int slot) => (bool)KitGet(KitLaneRecord(engine, slot), "wake");
// The slot's ColdRecoverySchedule.Node, null until the slot first enters the cold lane.
object KitColdNode(object engine, int slot) => KitGet(KitLaneRecord(engine, slot), "node");
object KitColdSchedule(object engine) => KitGet(KitAuditLanes(engine), "_schedule");

// RetainedConsumeEntry.Stale (the engine root in the aac2d6a layout, which has no entry). ResultConsumer and RestoreTriggers declare a Stale of another shape ahead of the entry in KitOwner's
// order, so the stale check of a packet against a camera is addressed on the entry itself.
string KitStale(object engine, object slot, object camera) =>
    (string)KitCall(KitMember(engine.GetType(), "_consume") is FieldInfo field ? field.GetValue(engine) : engine, "Stale", slot, camera);

// Binds a delta cache (null clears) to every component that reads it: the Suppression's ownership mirror, the scheduler, the admission policy, the consumer and the lifecycle.
void KitAttachDeltaCache(object engine, object cache)
{
    KitCall(KitSuppression(engine), "AttachDeltaCache", cache);
    KitCall(KitScheduler(engine), "AttachDeltaCache", cache);
    KitCall(KitConfirmation(engine), "AttachDeltaCache", cache);
    KitCall(KitConsumer(engine), "AttachDeltaCache", cache);
    KitCall(KitLifecycle(engine), "AttachDeltaCache", cache);
}

// Replaces the engine's delta cache and binds it to every component (production does both where it creates the cache). A fixture that sets "_deltaCache" by hand
// must use this (null clears both).
void KitSetDeltaCache(object engine, object cache)
{
    KitSet(engine, "_deltaCache", cache);
    KitAttachDeltaCache(engine, cache);
}

// Sets the packet generation (on the packet guards part; the engine root in the aac2d6a layout). The hide scheduler stamps and compares against it there, and the consume context copies it, so nothing else holds a value.
void KitSetGeneration(object engine, int generation) => KitSet(KitGuards(engine), "_generation", generation);

// A fresh hide-budget frame: the next scheduler BeginFrame resets the per-frame budgets.
void KitNewFrame(object engine) => KitSet(KitScheduler(engine), "_budgetFrame", -1);

Type KitBoxType(Assembly assembly) => assembly.GetType("FuckThisCulling.Engine.QueryBoxes+Box", true);

object KitBox(object engine, int slot) => KitCall(KitBoxes(engine), "Get", slot);

void KitSetBox(object engine, int slot, object box) => KitCall(KitBoxes(engine), "Set", slot, box);

// "Registry ready": opens the registry (additions become late, dynamic registrations) and seals it with the per-slot arrays at capacity.
void KitOpenRegistry(object engine, int capacity)
{
    KitCall(KitRegistry(engine), "Open");
    KitCall(KitGet(engine, "_core"), "Seal", capacity);
}

// The slot the registry holds a renderer in, -1 when it is not registered.
int KitSlotOf(object engine, MeshRenderer renderer)
{
    var registry = KitRegistry(engine);
    var args = new object[] { renderer, 0 };
    return (bool)KitApiInvoke(KitApiMethod(registry.GetType(), 2, 2, "TryGetSlot"), registry, args) ? (int)args[1] : -1;
}

int KitAddCandidate(object engine, MeshRenderer renderer)
{
    KitCallAny(engine, "AddCandidate", renderer, renderer.GetComponent<MeshFilter>(), renderer.sharedMaterials);
    int slot = KitSlotOf(engine, renderer);
    if (slot < 0)
        throw new InvalidOperationException("Kit: AddCandidate did not register '" + renderer.name + "'");
    return slot;
}

int KitRegister(object engine, Renderer renderer)
{
    if (!(renderer is MeshRenderer mesh))
        throw new ArgumentException("Kit: only MeshRenderer can be registered, got " + (renderer == null ? "null" : renderer.GetType().Name));
    return KitAddCandidate(engine, mesh);
}

// A hand-built registry slot (renderer, kind, valid box) that bypasses AddCandidate; returns its slot. The registry places a bare candidate carrying only the
// renderer (null allowed) and kind, without indexing it by renderer; the per-slot lifecycle state was allocated by the registry's Seal (KitOpenRegistry).
int KitInjectEntry(object engine, MeshRenderer renderer, int kind)
{
    var registry = KitRegistry(engine);
    var candidate = KitEmpty(registry.GetType().GetNestedType("Candidate", KitNested) ?? throw new MissingMemberException(registry.GetType().FullName, "Candidate"));
    KitSet(candidate, "Renderer", renderer);
    KitSet(candidate, "Kind", kind);
    int slot = (int)KitGet(registry, "Count");
    KitCall(registry, "Place", slot, candidate);
    var box = Activator.CreateInstance(KitBoxType(engine.GetType().Assembly), true);
    KitSet(box, "valid", 1u);
    KitSetBox(engine, slot, box);
    return slot;
}

// ---- Concept accessors -----------------------------------------------------------------------------------------------------------

bool KitOwned(object engine, int slot) => (bool)KitCall(KitLedger(engine), "IsOwned", slot);
int KitOwnedCount(object engine) => (int)KitGet(KitLedger(engine), "OwnedCount");
bool KitDesired(object engine, int slot) => (bool)KitCall(KitCandidates(engine), "IsDesired", slot);
bool KitAdmitted(object engine, int slot) => (bool)KitCall(KitCandidates(engine), "IsAdmitted", slot);
bool KitWaiting(object engine, int slot) => (bool)KitCall(KitCandidates(engine), "IsWaiting", slot);
bool KitPending(object engine, int slot) => (bool)KitCall(KitHideQueue(engine), "IsPending", slot);
int KitPendingCount(object engine) => (int)KitGet(KitHideQueue(engine), "PendingCount");
int KitOccludedSamples(object engine, int slot) => (int)KitCall(KitCandidates(engine), "OccludedSamples", slot);
int KitDesiredCount(object engine) => (int)KitGet(KitCandidates(engine), "DesiredCount");
int KitWaitingCount(object engine) => (int)KitGet(KitCandidates(engine), "WaitingCount");
long KitConfirmationClock(object engine) => (long)KitGet(KitCandidates(engine), "ConfirmationClock");
int KitConfirmationHead(object engine) => (int)KitGet(KitCandidates(engine), "ConfirmationHead");
int KitConfirmationTail(object engine) => (int)KitGet(KitCandidates(engine), "ConfirmationTail");
int[] KitSuppressed(object engine)
{
    var ledger = KitLedger(engine);
    return new[] { (int)KitCall(ledger, "SuppressedCount", 0), (int)KitCall(ledger, "SuppressedCount", 1), (int)KitCall(ledger, "SuppressedCount", 2) };
}
int[] KitInFrustum(object engine)
{
    var candidates = KitCandidates(engine);
    var counts = new int[3];
    for (int kind = 0; kind < counts.Length; kind++)
        counts[kind] = (int)KitCall(candidates, "InFrustumCount", kind);
    return counts;
}
int[] KitAlreadyDisabled(object engine)
{
    var hideQueue = KitHideQueue(engine);
    var counts = new int[3];
    for (int kind = 0; kind < counts.Length; kind++)
        counts[kind] = (int)KitCall(hideQueue, "AlreadyDisabledCount", kind);
    return counts;
}
int[] KitEligible(object engine)
{
    var registry = KitRegistry(engine);
    var counts = new int[3];
    for (int kind = 0; kind < counts.Length; kind++)
        counts[kind] = (int)KitCall(registry, "EligibleCount", kind);
    return counts;
}
MeshRenderer KitRenderer(object engine, int slot) => (MeshRenderer)KitCall(KitRegistry(engine), "Renderer", slot);
int KitVersion(object engine, int slot) => (int)KitCall(KitRegistry(engine), "Version", slot);
bool KitRetired(object engine, int slot) => (bool)KitCall(KitRegistry(engine), "IsRetired", slot);
int KitKind(object engine, int slot) => Convert.ToInt32(KitCall(KitRegistry(engine), "Kind", slot));

// Integral counters (StateWrites, HideTransitions, RestoreTransitions, ApplyOperations, ...) and millisecond timers.
long KitStat(object engine, string counterName) => Convert.ToInt64(KitGet(engine, counterName));
double KitTimingMs(object engine, string timerName) => Convert.ToDouble(KitGet(engine, timerName));

// ---- Transitions -----------------------------------------------------------------------------------------------------------------

// Hide/Restore are RendererSuppression's transitions (EngineCore.Suppression), not engine methods; a hide through the kit is the ordinary proof-backed flavour.
void KitHide(object engine, int slot) => KitCall(KitSuppression(engine), "Hide", slot, "Proven");
void KitRestore(object engine, int slot) => KitCall(KitSuppression(engine), "Restore", slot);
void KitSeedStartup(object engine, int slot) => KitCall(KitSuppression(engine), "SeedStartupVisibility", slot);
void KitRestoreAll(object engine) => KitCall(engine, "RestoreAll");
void KitDispose(object engine) => KitCall(engine, "Dispose");
void KitRetire(object engine, int slot) => KitCall(KitLifecycle(engine), "Retire", slot);
// ConsumeContext (the engine-root values a consume reads) as the engine's Context() copies them, with DebugVisible = debug.
object KitConsumeContext(object engine, bool debug)
{
    var type = engine.GetType().Assembly.GetType("FuckThisCulling.Engine.ConsumeContext", true);
    return Activator.CreateInstance(type, KitInstance, null, new object[] { debug, KitGet(KitOptic(engine), "_opticLive"), KitGet(engine, "Frozen"), KitGet(engine, "_disposed"), KitGet(engine, "_invalid"), KitGet(KitHostOf(engine), "Mode"), KitGeneration(engine) }, null);
}

// The RetainedSample of the engine's _retained packet slot (a fixture sets it), the default "no retained packet" sample when it is null.
object KitSampleOf(object engine)
{
    var retained = KitGet(engine, "_retained");
    return retained == null ? Activator.CreateInstance(engine.GetType().Assembly.GetType("FuckThisCulling.Engine.RetainedSample", true)) : KitCallAny(engine, "SampleOf", retained);
}

void KitConsume(object engine, uint[] data, bool debug) => KitCall(KitConsumer(engine), "ConsumeData", data, KitSampleOf(engine), KitConsumeContext(engine, debug), null);

// The consumer's end-of-pump sequence for an already decoded result (confirmation drain unless held, then the hide pump).
void KitPump(object engine, bool debug) => KitCall(KitConsumer(engine), "PumpSuppression", KitConsumeContext(engine, debug));

// Compiled, allocation-free consume and pump bound to this engine's consumer: consume(data, debug) is KitConsume, pump(debug) is KitPump. The sample is read from the
// engine's _retained slot and the context from the engine's root fields on every call, as the engine copies them, so a later _retained/_opticLive change is seen.
(Action<uint[], bool> consume, Action<bool> pump) KitConsumeFns(object engine)
{
    var engineType = engine.GetType();
    var consumer = KitConsumer(engine);
    var consumerType = consumer.GetType();
    var sampleType = engineType.Assembly.GetType("FuckThisCulling.Engine.RetainedSample", true);
    var contextType = engineType.Assembly.GetType("FuckThisCulling.Engine.ConsumeContext", true);
    System.Linq.Expressions.Expression PartMember(object part, string name)
    {
        var partType = part.GetType();
        var member = KitMember(partType, name) ?? throw new MissingMemberException(partType.FullName, name);
        return System.Linq.Expressions.Expression.MakeMemberAccess(System.Linq.Expressions.Expression.Constant(part, member.DeclaringType), member);
    }
    System.Linq.Expressions.Expression Member(string name) => PartMember(engine, name);
    var hostField = (FieldInfo)KitMember(engineType, "_host") ?? throw new MissingFieldException(engineType.FullName, "_host");
    var mode = System.Linq.Expressions.Expression.Property(Member("_host"), hostField.FieldType.GetProperty("Mode") ?? throw new MissingMemberException(hostField.FieldType.FullName, "Mode"));
    var debug = System.Linq.Expressions.Expression.Parameter(typeof(bool), "debug");
    var data = System.Linq.Expressions.Expression.Parameter(typeof(uint[]), "data");
    var sample = System.Linq.Expressions.Expression.Variable(sampleType, "sample");
    var context = System.Linq.Expressions.Expression.Variable(contextType, "context");
    var contextConstructor = contextType.GetConstructors(KitInstance).Single();
    var makeContext = System.Linq.Expressions.Expression.Assign(context, System.Linq.Expressions.Expression.New(contextConstructor, debug, PartMember(KitOptic(engine), "_opticLive"), Member("Frozen"), Member("_disposed"), Member("_invalid"), mode, PartMember(KitGuards(engine), "_generation")));
    var sampleOwner = KitOwner(engine, "SampleOf");
    var sampleMethod = KitOwnerMethod(sampleOwner, "SampleOf");
    var retained = Member("_retained");
    var makeSample = System.Linq.Expressions.Expression.Assign(sample, System.Linq.Expressions.Expression.Condition(
        System.Linq.Expressions.Expression.Equal(retained, System.Linq.Expressions.Expression.Constant(null, retained.Type)),
        System.Linq.Expressions.Expression.Default(sampleType),
        System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Constant(sampleOwner, sampleOwner.GetType()), sampleMethod, retained)));
    var consumeMethod = consumerType.GetMethod("ConsumeData", KitInstance) ?? throw new MissingMethodException(consumerType.FullName, "ConsumeData");
    var pumpMethod = consumerType.GetMethod("PumpSuppression", KitInstance) ?? throw new MissingMethodException(consumerType.FullName, "PumpSuppression");
    var self = System.Linq.Expressions.Expression.Constant(consumer, consumerType);
    var consumeBody = System.Linq.Expressions.Expression.Block(new[] { sample, context }, makeSample, makeContext,
        System.Linq.Expressions.Expression.Call(self, consumeMethod, data, sample, context, System.Linq.Expressions.Expression.Constant(null, typeof(Action<int>))));
    var pumpBody = System.Linq.Expressions.Expression.Block(new[] { context }, makeContext, System.Linq.Expressions.Expression.Call(self, pumpMethod, context));
    var consume = System.Linq.Expressions.Expression.Lambda<Action<uint[], bool>>(consumeBody, data, debug).Compile();
    var pump = System.Linq.Expressions.Expression.Lambda<Action<bool>>(pumpBody, debug).Compile();
    return (consume, pump);
}

// ---- Perfect Culling gate hold observer ------------------------------------------------------------------------------------------
// The GateHoldTracker (EngineCore.GateHoldTracker) is the gate's IPcGateHoldObserver. A snippet cannot declare another observer type. The engine constructor binds the tracker
// (PcGeometryGate.BindHoldObserver(tracker, host.Report)), which also replaces the gate's retained-log sink with the host's Report; KitBindGateObserver rebinds it after KitUnbindGateObserver,
// which is the engine Dispose step (the gate keeps a newer binding).

object KitGateTracker(object engine) => KitGet(engine, "_core.GateHoldTracker");
object KitGateObserver(object engine) => KitGateTracker(engine);
void KitBindGateObserver(object engine)
{
    var host = KitHostOf(engine);
    var report = (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), host, host.GetType().GetMethod("Report", KitInstance));
    KitCall(KitGate(engine), "BindHoldObserver", KitGateTracker(engine), report);
}
void KitUnbindGateObserver(object engine) => KitCall(KitGate(engine), "UnbindHoldObserver", KitGateTracker(engine));
bool KitGateHeld(object engine, int slot) => (bool)KitCall(KitGateHolds(engine), "IsHeld", slot);
int KitGateHeldCount(object engine) => (int)KitGet(KitGateTracker(engine), "HeldCount");
void KitGateDetailHidden(object engine, Renderer renderer) => KitCall(KitGateObserver(engine), "DetailHidden", renderer);
void KitGateDetailDrawable(object engine, Renderer renderer) => KitCall(KitGateObserver(engine), "DetailDrawable", renderer);
void KitGateAllDetailsDrawable(object engine) => KitCall(KitGateObserver(engine), "AllDetailsDrawable");

// ---- Query packets ---------------------------------------------------------------------------------------------------------------

object KitPacket(object engine, uint[] data, uint token)
{
    var packet = KitNewQuerySlot(engine);
    KitSet(packet, "token", token);
    KitSet(packet, "generation", KitGeneration(engine));
    KitSet(packet, "data", data);
    KitSet(packet, "queryProjection", Matrix4x4.identity);
    KitSnapshotCoverage(engine, packet);
    return packet;
}

// Retained-packet consumption on a fresh frame budget.
void KitConsumePacket(object engine, object packet)
{
    KitSet(engine, "_retained", packet);
    KitNewFrame(engine);
    KitCallAny(engine, "ConsumeRetained", "");
}

// ---- Settings owner entries (measurement snippets) -------------------------------------------------------------------------------
// A settings owner is a PluginSettings (get-only ConfigEntry<T> properties) or, for the aac2d6a baseline DLL, the Plugin (ConfigEntry<T>
// fields). These helpers hide the difference so one snippet runs against both DLLs. Entry names are the owner's member names, so the five settings the aac2d6a Plugin names differently are
// addressed by either name (_hiZSetting/EnableHiZCulling, _debugSetting/KeepAllResearchGeometryVisible,
// _overlaySetting/Overlay, _overlayCorner/OverlayCorner, _overlayScale/OverlayScale).
bool KitIsConfigEntry(Type type) => type.IsGenericType && type.GetGenericTypeDefinition().FullName == "BepInEx.Configuration.ConfigEntry`1";

// Every ConfigEntry<T> of the owner, in declaration order: the properties when it has any, else the fields.
List<(string name, Type type, object entry)> KitSettingEntries(object owner)
{
    var type = owner.GetType();
    var entries = new List<(string name, Type type, object entry)>();
    foreach (var property in type.GetProperties(KitInstance))
        if (property.GetIndexParameters().Length == 0 && KitIsConfigEntry(property.PropertyType))
            entries.Add((property.Name, property.PropertyType, property.GetGetMethod(true).Invoke(owner, null)));
    if (entries.Count != 0)
        return entries;
    foreach (var field in type.GetFields(KitInstance))
        if (KitIsConfigEntry(field.FieldType))
            entries.Add((field.Name, field.FieldType, field.GetValue(owner)));
    return entries;
}

// The entry named by the first of names that the owner has as a ConfigEntry<T> member (legacy name first, new name second), else null.
object KitSettingEntryOrNull(object owner, params string[] names)
{
    var entries = KitSettingEntries(owner);
    foreach (var name in names)
        foreach (var item in entries)
            if (item.name == name)
                return item.entry;
    return null;
}

object KitSettingEntry(object owner, params string[] names) =>
    KitSettingEntryOrNull(owner, names) ?? throw new MissingMemberException(owner.GetType().FullName, string.Join(" | ", names));

// ---- Plugin API (measurement snippets) -------------------------------------------------------------------------------------------
// KitPluginApi(assembly) resolves the plugin entry points tests/measurement uses (Awake check, mode switch, engine/gate access, runtime
// measurement start/sample/stop, settings owner) once per assembly. It probes the current owners first, then the aac2d6a ones (aac2d6a has no Plugin.Settings and binds the entries as
// Plugin fields):
//   mode/engine/gate  HiZController.Mode/SetMode/Engine/Gate on the controller the plugin holds (field _controller), else Plugin.Mode/SetMode/_engine/_gate
//   measurement       static RuntimeMeasurement.Active/Start/Sample/Stop (namespaces FuckThisCulling[.Raid|.Diagnostics]), else static
//                     Plugin.ActiveRuntimeMeasurement/StartRuntimeMeasurement/SampleRuntimeMeasurement/StopRuntimeMeasurement
// A name found in neither layout throws a MissingMemberException that lists both candidates. Read entries with KitApiGet<T>(api, key):
//   pluginType, engineType, measurementType (Type), layout (string, "<mode owner>/<measurement owner>" for diagnostics)
//   awakeFinished  Func<object,bool>                 plugin -> the controller (_controller; the plugin itself at aac2d6a) and _benchmark exist
//   benchmark      Func<object,object>               plugin -> the Benchmark instance (_benchmark on the plugin or controller)
//   settings       Func<object,object>               plugin -> the settings owner: Plugin.Settings (PluginSettings) when the assembly has one,
//                                                    else the plugin itself (aac2d6a: ConfigEntry<T> fields on Plugin); see KitSettingEntries
//   setMode        Func<object,Action<int>>          plugin -> compiled immediate mode switch (A=0, D=3): HiZController.SetMode / Plugin.SetMode
//   readMode       Func<object,Func<int>>            plugin -> compiled Mode reader
//   readEngine     Func<object,Func<object>>         plugin -> compiled engine reader (null while no engine exists)
//   readGate       Func<object,object>               plugin -> the PcGeometryGate instance
//   activeMeasurement Func<object>                   the static active runtime-measurement session (null when none)
//   startMeasurement  Func<string,string,object,object>  (csvPath, provenance, plugin) -> new session
//   sampleMeasurement Func<int,int,object,double,int>    (frame, mode, engine, captureSeconds) -> row, compiled
//   stopMeasurement   Func<object,string>            (plugin) -> stops the active session, returns its report
//   stopSession       Func<object,object,string>     (session, plugin) -> stops one retained session
// The host argument of Start/Stop is the HiZController (the plugin at aac2d6a); callers always pass the plugin.
T KitApiGet<T>(object api, string key) => (T)((Dictionary<string, object>)api)[key];

Type KitApiType(Assembly assembly, string simpleName)
{
    foreach (var ns in new[] { "FuckThisCulling", "FuckThisCulling.Diagnostics" })
    {
        var type = assembly.GetType(ns + "." + simpleName, false);
        if (type != null)
            return type;
    }
    return null;
}

MemberInfo KitApiMember(Type type, params string[] names)
{
    foreach (var name in names)
    {
        var member = KitMember(type, name);
        if (member != null)
            return member;
    }
    throw new MissingMemberException(type.FullName, string.Join(" | ", names));
}

MethodInfo KitApiMethod(Type type, int minParameters, int maxParameters, params string[] names)
{
    foreach (var name in names)
        for (var t = type; t != null; t = t.BaseType)
            foreach (var method in t.GetMethods(KitAll))
                if (method.Name == name && !method.IsGenericMethodDefinition && method.GetParameters().Length >= minParameters && method.GetParameters().Length <= maxParameters)
                    return method;
    throw new MissingMethodException(type.FullName, string.Join(" | ", names));
}

Type KitApiMemberType(MemberInfo member) => member is FieldInfo field ? field.FieldType : ((PropertyInfo)member).PropertyType;

bool KitApiIsStatic(MemberInfo member) => member is FieldInfo field ? field.IsStatic : ((PropertyInfo)member).GetGetMethod(true).IsStatic;

// Compiled reader of a field/property: no reflection per call (the measurement ticks read mode and engine every frame).
Func<T> KitApiReader<T>(object target, MemberInfo member)
{
    var access = System.Linq.Expressions.Expression.MakeMemberAccess(KitApiIsStatic(member) ? null : System.Linq.Expressions.Expression.Constant(target, member.DeclaringType), member);
    return System.Linq.Expressions.Expression.Lambda<Func<T>>(System.Linq.Expressions.Expression.Convert(access, typeof(T))).Compile();
}

Delegate KitApiBind(MethodInfo method, Type delegateType)
{
    var parameters = delegateType.GetMethod("Invoke").GetParameters().Select(p => System.Linq.Expressions.Expression.Parameter(p.ParameterType, p.Name)).ToArray();
    int offset = method.IsStatic ? 0 : 1;
    var call = System.Linq.Expressions.Expression.Call(method.IsStatic ? null : System.Linq.Expressions.Expression.Convert(parameters[0], method.DeclaringType), method, method.GetParameters().Select((p, i) => (System.Linq.Expressions.Expression)System.Linq.Expressions.Expression.Convert(parameters[i + offset], p.ParameterType)));
    var result = delegateType.GetMethod("Invoke").ReturnType;
    return System.Linq.Expressions.Expression.Lambda(delegateType, result == typeof(void) ? (System.Linq.Expressions.Expression)call : System.Linq.Expressions.Expression.Convert(call, result), parameters).Compile();
}

object KitApiInvoke(MethodInfo method, object target, object[] args)
{
    try
    {
        return method.Invoke(method.IsStatic ? null : target, args);
    }
    catch (TargetInvocationException ex)
    {
        throw new Exception("Kit: " + method.DeclaringType.Name + "." + method.Name + " failed: " + (ex.InnerException ?? ex).Message, ex.InnerException ?? ex);
    }
}

// The static active-runtime-measurement member of an assembly, null when it has neither layout's member.
MemberInfo KitApiActiveMember(Assembly assembly)
{
    var holder = KitApiType(assembly, "RuntimeMeasurement");
    if (holder != null)
        return KitMember(holder, "Active");
    var plugin = assembly.GetType("FuckThisCulling.Plugin", false);
    return plugin == null ? null : KitMember(plugin, "ActiveRuntimeMeasurement");
}

// Compiled reader of the assembly's static active measurement session, or null when the assembly has no such member (older builds).
Func<object> KitPluginActive(Assembly assembly)
{
    var member = KitApiActiveMember(assembly);
    return member == null ? null : KitApiReader<object>(null, member);
}

object KitPluginApi(Assembly assembly)
{
    var pluginType = assembly.GetType("FuckThisCulling.Plugin", true);
    var engineType = assembly.GetType("FuckThisCulling.Engine.VisibilityEngine", true);
    var controllerType = KitApiType(assembly, "HiZController");
    var holder = KitApiType(assembly, "RuntimeMeasurement");
    var ownerType = controllerType ?? pluginType;
    var modeMember = KitApiMember(ownerType, "Mode");
    var engineMember = KitApiMember(ownerType, "Engine", "_engine");
    var gateMember = KitApiMember(ownerType, "Gate", "_gate");
    // The settings owner: Plugin.Settings (a PluginSettings) when the assembly has one, else the plugin itself (aac2d6a keeps its ConfigEntry<T> fields there).
    var settingsMember = assembly.GetType("FuckThisCulling.PluginSettings", false) == null ? null : KitApiMember(pluginType, "Settings");
    Func<object, object> settingsOf = plugin =>
    {
        if (plugin == null)
            throw new ArgumentNullException("plugin");
        if (settingsMember == null)
            return plugin;
        return KitRead(plugin, settingsMember.Name) ?? throw new InvalidOperationException("Kit: Plugin.Settings is null; actual Awake has not finished");
    };
    // SetMode is the immediate switch on both owners (HiZController.SetMode, Plugin.SetMode); HiZController.RequestMode only writes the checkbox.
    var setModeMethod = KitApiMethod(ownerType, 1, 1, "SetMode");
    var activeMember = KitApiActiveMember(assembly) ?? throw new MissingMemberException(assembly.GetName().Name, "RuntimeMeasurement.Active | Plugin.ActiveRuntimeMeasurement");
    var measurementType = KitApiMemberType(activeMember);
    var startMethod = holder != null ? KitApiMethod(holder, 2, 4, "Start") : KitApiMethod(pluginType, 2, 4, "StartRuntimeMeasurement");
    var sampleMethod = holder != null ? KitApiMethod(holder, 4, 4, "Sample") : KitApiMethod(pluginType, 4, 4, "SampleRuntimeMeasurement");
    var stopMethod = holder != null ? KitApiMethod(holder, 0, 1, "Stop") : KitApiMethod(pluginType, 0, 1, "StopRuntimeMeasurement");
    var sessionStop = KitApiMethod(measurementType, 0, 2, "Stop");
    if (!startMethod.IsStatic || !sampleMethod.IsStatic || !stopMethod.IsStatic)
        throw new InvalidOperationException("Kit: runtime measurement Start/Sample/Stop must be static");
    // The component that owns Mode/engine/gate for a plugin instance: the controller field the plugin holds, else the plugin.
    Func<object, object> ownerOf = plugin =>
    {
        if (plugin == null)
            throw new ArgumentNullException("plugin");
        if (controllerType == null || controllerType.IsInstanceOfType(plugin))
            return plugin;
        for (var t = plugin.GetType(); t != null; t = t.BaseType)
        {
            foreach (var field in t.GetFields(KitAll))
                if (!field.IsStatic && field.FieldType == controllerType)
                    return field.GetValue(plugin);
            foreach (var property in t.GetProperties(KitAll))
                if (property.CanRead && property.PropertyType == controllerType && property.GetIndexParameters().Length == 0 && !property.GetGetMethod(true).IsStatic)
                    return property.GetValue(plugin, null);
        }
        throw new MissingFieldException(pluginType.FullName, controllerType.Name);
    };
    Func<object, object> requireOwner = plugin => ownerOf(plugin) ?? throw new InvalidOperationException("Kit: " + ownerType.Name + " does not exist yet; actual Awake has not finished");
    Func<object, object> benchmarkOf = plugin =>
    {
        foreach (var holderObject in new[] { plugin, ownerOf(plugin) })
            if (holderObject != null && KitMember(holderObject.GetType(), "_benchmark") != null)
                return KitRead(holderObject, "_benchmark");
        throw new MissingMemberException(pluginType.FullName, "_benchmark (on " + pluginType.Name + " or " + ownerType.Name + ")");
    };
    // Start/Stop take the host the layout wants: the plugin in aac2d6a, the controller in the current layout.
    Func<Type, object, object> hostFor = (parameterType, plugin) =>
    {
        if (plugin == null || parameterType.IsInstanceOfType(plugin))
            return plugin;
        var own = ownerOf(plugin);
        return parameterType.IsInstanceOfType(own) ? own : throw new InvalidCastException("Kit: neither the plugin nor its owner is a " + parameterType.Name);
    };
    Func<string, string, object, object> start = (csvPath, provenance, plugin) =>
    {
        var parameters = startMethod.GetParameters();
        var args = new object[parameters.Length];
        args[0] = csvPath;
        args[1] = provenance;
        for (int i = 2; i < args.Length; i++)
            args[i] = i == 2 ? hostFor(parameters[i].ParameterType, plugin) : parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;
        return KitApiInvoke(startMethod, null, args);
    };
    Func<object, string> stop = plugin =>
    {
        var parameters = stopMethod.GetParameters();
        return (string)KitApiInvoke(stopMethod, null, parameters.Length == 0 ? new object[0] : new[] { hostFor(parameters[0].ParameterType, plugin) });
    };
    // RuntimeMetrics.Stop takes (PluginSettings, HiZController) in the current layout, (Plugin) at aac2d6a; each parameter is filled by type.
    Func<object, object, string> stopSession = (session, plugin) =>
    {
        var parameters = sessionStop.GetParameters();
        var args = new object[parameters.Length];
        for (int i = 0; i < args.Length; i++)
            args[i] = parameters[i].ParameterType.FullName == "FuckThisCulling.PluginSettings" ? settingsOf(plugin) : hostFor(parameters[i].ParameterType, plugin);
        return (string)KitApiInvoke(sessionStop, session, args);
    };
    return new Dictionary<string, object>
    {
        { "pluginType", pluginType },
        { "engineType", engineType },
        { "measurementType", measurementType },
        { "layout", (controllerType != null ? "HiZController" : "Plugin") + "/" + (holder != null ? "RuntimeMeasurement" : "Plugin") },
        { "benchmark", benchmarkOf },
        { "settings", settingsOf },
        { "awakeFinished", (Func<object, bool>)(plugin => ownerOf(plugin) != null && benchmarkOf(plugin) != null) },
        { "setMode", (Func<object, Action<int>>)(plugin =>
            {
                var owner = requireOwner(plugin);
                var mode = System.Linq.Expressions.Expression.Parameter(typeof(int), "mode");
                var call = System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Constant(owner, setModeMethod.DeclaringType), setModeMethod, System.Linq.Expressions.Expression.Convert(mode, setModeMethod.GetParameters()[0].ParameterType));
                return System.Linq.Expressions.Expression.Lambda<Action<int>>(call, mode).Compile();
            }) },
        { "readMode", (Func<object, Func<int>>)(plugin => KitApiReader<int>(requireOwner(plugin), modeMember)) },
        { "readEngine", (Func<object, Func<object>>)(plugin => KitApiReader<object>(requireOwner(plugin), engineMember)) },
        { "readGate", (Func<object, object>)(plugin => KitApiReader<object>(requireOwner(plugin), gateMember)()) },
        { "activeMeasurement", KitApiReader<object>(null, activeMember) },
        { "startMeasurement", start },
        { "sampleMeasurement", (Func<int, int, object, double, int>)KitApiBind(sampleMethod, typeof(Func<int, int, object, double, int>)) },
        { "stopMeasurement", stop },
        { "stopSession", stopSession },
    };
}
