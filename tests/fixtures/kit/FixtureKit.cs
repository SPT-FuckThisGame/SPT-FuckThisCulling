// Fixture kit: a block of constants and local functions that Invoke-Bridge.ps1 pastes into a bridge snippet in place of its FIXTURE_KIT placeholder.
// Conventions
// - Every identifier starts with Kit, so it cannot collide with a fixture's own helpers. The kit reads no variable of the host snippet.
// - Nothing here executes at insertion. The kit text is inserted before the other substitutions, so its BIN, OUT and SPT tokens resolve.
// - Members are addressed by today's production names (src/FuckThisCulling/Engine/**). A missing member throws and names it.
//   Concept accessors (KitOwned, KitHide, ...) are the only place a fixture's snippet should name an engine member.
// - KitGet/KitSet take dotted paths ("StableQueries.Value", "Mode"). Each segment is a field or property, instance or static, public or
//   private, found on the type or any base type. A System.Type target addresses that type's static members.
// - KitSet converts numbers/enums/strings to the target member type (so KitSet(entry,"kind",1) sets a byte). A "Value" path goes through
//   ConfigEntry's setter and is clamped by its AcceptableValueRange; use "<Setting>._typedValue" to write an unclamped value.
// - Settings and host (post-WP1.1):
//   * KitSettings returns a PluginSettings bound by PluginSettings.Bind(new ConfigFile(...), null, null): real defaults, no drawers, no
//     side effects. Overrides address entries by PluginSettings property name (legacy Plugin private names are not accepted).
//   * KitHost returns a TestHost (the fixture IEngineHost in Engine/IEngineHost.cs). engineLive becomes its EngineLiveProbe and is
//     re-evaluated on every EngineLive read. Mode/DebugVisible are plain settable properties; Report* calls are recorded on it.
//   * KitEngine assigns _settings and _host directly (no entry copying) and leaves _resolveActorMaskShader null, which the engine treats
//     like a missing shader (IgnoreActors fails open). gate null creates a default PcGeometryGate (BindPcDetailHooks needs one).
//   * KitRaidState/KitBundleAssets/KitStartupTimeline build the preparation-only collaborators; KitPreparation builds a StartupPreparation from
//     them plus a KitHost, KitSettings and a gate through its production constructor.
// - KitPacket sets generation to the engine's _generation. Callers store the packet (engine _slots / _retained) as their fixture requires.
const BindingFlags KitAll = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
const BindingFlags KitInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
const BindingFlags KitNested = BindingFlags.Public | BindingFlags.NonPublic;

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

// Instance of a private nested type of the owner (an engine instance or the engine Type), e.g. "Entry", "Slot", "Box".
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
    var bind = settingsType.GetMethods(KitAll).FirstOrDefault(m => m.Name == "Bind" && m.IsStatic && !m.IsGenericMethodDefinition && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == configType)
        ?? throw new MissingMethodException(settingsType.FullName, "Bind(ConfigFile, Action<ConfigEntryBase>, Action<ConfigEntryBase>)");
    var settings = KitApiInvoke(bind, null, new object[] { config, null, null });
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
// host is a KitHost (a null host is the map-only preparation: build that with KitNew(engineType, "StartupPreparation")). gate may be null.
object KitPreparation(Assembly assembly, object host, object settings, object gate)
{
    var type = assembly.GetType("FuckThisCulling.Engine.VisibilityEngine", true).GetNestedType("StartupPreparation", KitNested)
        ?? throw new MissingMemberException("FuckThisCulling.Engine.VisibilityEngine", "StartupPreparation");
    var ctor = type.GetConstructors(KitInstance).FirstOrDefault(c => c.GetParameters().Length == 6)
        ?? throw new MissingMethodException(type.FullName, ".ctor(IEngineHost, PluginSettings, RaidState, BundleAssets, StartupTimeline, PcGeometryGate)");
    return ctor.Invoke(new[] { host ?? throw new ArgumentNullException("host"), settings ?? throw new ArgumentNullException("settings"), KitRaidState(assembly), KitBundleAssets(assembly), KitStartupTimeline(assembly), gate });
}

// The field initialization an uninitialized VisibilityEngine skips, as DisabledLodCpuFixture needed it.
object KitEngine(Assembly assembly, int capacity, object settings, object host, object gate)
{
    settings = settings ?? throw new ArgumentNullException("settings");
    host = host ?? KitHost(assembly, null, 0);
    var engineType = assembly.GetType("FuckThisCulling.Engine.VisibilityEngine", true);
    var engine = KitEmpty(engineType);
    KitSet(engine, "_settings", settings);
    KitSet(engine, "_host", host);
    KitSet(engine, "_resolveActorMaskShader", null);
    KitSet(engine, "_pc", gate ?? Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate", true), true));
    foreach (var name in new[] { "_entries", "_owned", "_desired", "_retry", "_waiting", "_levels", "_rendererIndex", "_ownerEntries", "_scanSeen", "_dynamicEntries", "_coverageAuditEntries", "_dirtyBounds", "_freeDynamicEntries", "_ownerQueue", "_queuedOwners", "_retiredOwners", "_activationDeadline", "_lodGroups", "_disabledLodQueue", "_disabledLodActive", "_disabledLodRenderers", "_disabledLodMembers", "_disabledLodShadowMembers" })
    {
        var field = engineType.GetField(name, KitInstance) ?? throw new MissingFieldException(engineType.FullName, name);
        field.SetValue(engine, Activator.CreateInstance(field.FieldType));
    }
    foreach (var name in new[] { "Eligible", "InFrustum", "Suppressed", "AlreadyDisabled" })
        KitSet(engine, name, new int[3]);
    KitSet(engine, "_mask", -1);
    KitSet(engine, "_registryReady", true);
    KitSet(engine, "_generation", 1);
    KitSet(engine, "_pendingHead", -1);
    KitSet(engine, "_pendingTail", -1);
    KitSet(engine, "_budgetFrame", -1);
    KitSet(engine, "_coverageFrame", -1);
    KitSet(engine, "hideWarmupStartedAt", double.NaN);
    KitSet(engine, "_boxes", Array.CreateInstance(engineType.GetNestedType("Box", KitNested), capacity));
    KitSet(engine, "_applyQueue", new int[capacity]);
    KitSet(engine, "_slots", Array.CreateInstance(engineType.GetNestedType("Slot", KitNested), 3));
    KitSet(engine, "_deltaCache", Activator.CreateInstance(assembly.GetType("FuckThisCulling.Engine.VisibilityDeltaCache", true), KitInstance, null, new object[] { capacity }, null));
    // The constructor reads these two from the settings; an uninitialized engine would keep the field defaults.
    KitSet(engine, "_disableLods", KitGet(settings, "DisableHiddenLodGroups.Value"));
    KitSet(engine, "_disabledLodBudgetFrame", -1);
    KitSet(engine, "_depthMapping", KitGet(settings, "FlipDepthY.Value"));
    // Two bits per lane (bit 0 held, bit 1 hidden); the engine's SyncHeldBit keeps them, the GPU upload is not exercised.
    KitSet(engine, "_heldBits", new uint[(capacity + 15) / 16]);
    KitSet(engine, "_heldDirtyMin", int.MaxValue);
    KitSet(engine, "_heldDirtyMax", -1);
    KitCall(engine, "CaptureShadowPolicy");
    KitCall(engine, "BindPcDetailHooks");
    return engine;
}

object KitHostOf(object engine) => KitGet(engine, "_host");

object KitSettingsOf(object engine) => KitGet(engine, "_settings");

object KitGate(object engine) => KitGet(engine, "_pc");

// ---- Registry --------------------------------------------------------------------------------------------------------------------

object KitEntry(object engine, int slot) => ((System.Collections.IList)KitGet(engine, "_entries"))[slot];

int KitAddCandidate(object engine, MeshRenderer renderer)
{
    KitCall(engine, "AddCandidate", renderer, renderer.GetComponent<MeshFilter>(), renderer.sharedMaterials);
    var index = (System.Collections.IDictionary)KitGet(engine, "_rendererIndex");
    if (!index.Contains(renderer))
        throw new InvalidOperationException("Kit: AddCandidate did not register '" + renderer.name + "'");
    return (int)index[renderer];
}

int KitRegister(object engine, Renderer renderer)
{
    if (!(renderer is MeshRenderer mesh))
        throw new ArgumentException("Kit: only MeshRenderer can be registered, got " + (renderer == null ? "null" : renderer.GetType().Name));
    return KitAddCandidate(engine, mesh);
}

// A hand-built registry slot (renderer, kind, valid box) that bypasses AddCandidate; returns its slot.
int KitInjectEntry(object engine, MeshRenderer renderer, int kind)
{
    var entry = KitNew(engine, "Entry");
    KitSet(entry, "renderer", renderer);
    KitSet(entry, "kind", kind);
    var entries = (System.Collections.IList)KitGet(engine, "_entries");
    int slot = entries.Count;
    entries.Add(entry);
    var box = KitNew(engine, "Box");
    KitSet(box, "valid", 1u);
    ((Array)KitGet(engine, "_boxes")).SetValue(box, slot);
    return slot;
}

// ---- Concept accessors -----------------------------------------------------------------------------------------------------------

bool KitOwned(object engine, int slot) => (bool)KitGet(KitEntry(engine, slot), "owned");
int KitOwnedCount(object engine) => ((System.Collections.IList)KitGet(engine, "_owned")).Count;
bool KitDesired(object engine, int slot) => (bool)KitGet(KitEntry(engine, slot), "desired");
bool KitAdmitted(object engine, int slot) => (bool)KitGet(KitEntry(engine, slot), "admitted");
bool KitWaiting(object engine, int slot) => (bool)KitGet(KitEntry(engine, slot), "waiting");
bool KitPending(object engine, int slot) => (bool)KitGet(KitEntry(engine, slot), "pending");
int KitPendingCount(object engine) => (int)KitGet(engine, "_pendingCount");
int KitOccludedSamples(object engine, int slot) => (int)KitGet(KitEntry(engine, slot), "occludedSamples");
int[] KitSuppressed(object engine) => (int[])((int[])KitGet(engine, "Suppressed")).Clone();
int[] KitInFrustum(object engine) => (int[])((int[])KitGet(engine, "InFrustum")).Clone();
int[] KitAlreadyDisabled(object engine) => (int[])((int[])KitGet(engine, "AlreadyDisabled")).Clone();
int[] KitEligible(object engine) => (int[])((int[])KitGet(engine, "Eligible")).Clone();
MeshRenderer KitRenderer(object engine, int slot) => (MeshRenderer)KitGet(KitEntry(engine, slot), "renderer");
int KitVersion(object engine, int slot) => (int)KitGet(KitEntry(engine, slot), "version");
bool KitRetired(object engine, int slot) => (bool)KitGet(KitEntry(engine, slot), "retired");
int KitKind(object engine, int slot) => Convert.ToInt32(KitGet(KitEntry(engine, slot), "kind"));

// Integral counters (StateWrites, HideTransitions, RestoreTransitions, ApplyOperations, ...) and millisecond timers.
long KitStat(object engine, string counterName) => Convert.ToInt64(KitGet(engine, counterName));
double KitTimingMs(object engine, string timerName) => Convert.ToDouble(KitGet(engine, timerName));

// ---- Transitions -----------------------------------------------------------------------------------------------------------------

void KitHide(object engine, int slot) => KitCall(engine, "Hide", slot);
void KitRestore(object engine, int slot) => KitCall(engine, "Restore", slot);
void KitRestoreAll(object engine) => KitCall(engine, "RestoreAll");
void KitDispose(object engine) => KitCall(engine, "Dispose");
void KitRetire(object engine, int slot) => KitCall(engine, "RetireEntry", slot);
void KitConsume(object engine, uint[] data, bool debug) => KitCall(engine, "ConsumeData", data, debug);

// ---- Perfect Culling gate hold observer ------------------------------------------------------------------------------------------
// The engine is the gate's IPcGateHoldObserver (explicit implementation forwarding to PcDetailHidden/PcDetailDrawable/PcDetailsDrawable); a snippet cannot
// declare another observer type. Bound by KitEngine (BindPcDetailHooks), which also replaces the gate's retained-log sink with the host's Report.

object KitGateObserver(object engine) => engine;
bool KitGateHeld(object engine, int slot) => (bool)KitGet(KitEntry(engine, slot), "lodGateHidden");
void KitGateDetailHidden(object engine, Renderer renderer) => KitCall(KitGateObserver(engine), "PcDetailHidden", renderer);
void KitGateDetailDrawable(object engine, Renderer renderer) => KitCall(KitGateObserver(engine), "PcDetailDrawable", renderer);
void KitGateAllDetailsDrawable(object engine) => KitCall(KitGateObserver(engine), "PcDetailsDrawable");

// ---- Query packets ---------------------------------------------------------------------------------------------------------------

object KitPacket(object engine, uint[] data, uint token)
{
    var packet = KitNew(engine, "Slot");
    KitSet(packet, "token", token);
    KitSet(packet, "generation", KitGet(engine, "_generation"));
    KitSet(packet, "data", data);
    KitSet(packet, "queryProjection", Matrix4x4.identity);
    KitCall(engine, "SnapshotCoverage", packet);
    return packet;
}

// Retained-packet consumption on a fresh frame budget.
void KitConsumePacket(object engine, object packet)
{
    KitSet(engine, "_retained", packet);
    KitSet(engine, "_budgetFrame", -1);
    KitCall(engine, "ConsumeRetained", "");
}

// ---- Settings owner entries (measurement snippets) -------------------------------------------------------------------------------
// A settings owner is a PluginSettings (get-only ConfigEntry<T> properties) or, for the aac2d6a baseline DLL, the Plugin (ConfigEntry<T>
// fields). These helpers hide the difference so one snippet runs against both DLLs. Entry names are the owner's member names, so the five
// settings renamed by WP1.1 differ per layout (_hiZSetting/EnableHiZCulling, _debugSetting/KeepAllResearchGeometryVisible,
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
// measurement start/sample/stop, settings owner) once per assembly. It probes the post-WP1.2 owners first, then the WP1.1 / aac2d6a
// ones (WP1.1 keeps Mode/_engine/_gate/Start/Stop on Plugin and adds Plugin.Settings; aac2d6a has no Plugin.Settings and binds the entries as
// Plugin fields):
//   mode/engine/gate  HiZController.Mode/SetMode/Engine/Gate on the controller the plugin holds (field _controller), else Plugin.Mode/SetMode/_engine/_gate
//   measurement       static RuntimeMeasurement.Active/Start/Sample/Stop (namespaces FuckThisCulling[.Raid|.Diagnostics]), else static
//                     Plugin.ActiveRuntimeMeasurement/StartRuntimeMeasurement/SampleRuntimeMeasurement/StopRuntimeMeasurement
// A name found in neither layout throws a MissingMemberException that lists both candidates. Read entries with KitApiGet<T>(api, key):
//   pluginType, engineType, measurementType (Type), layout (string, "<mode owner>/<measurement owner>" for diagnostics)
//   awakeFinished  Func<object,bool>                 plugin -> the controller (_controller; the plugin itself before WP1.2) and _benchmark exist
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
// The host argument of Start/Stop is the HiZController from WP1.2 on and the plugin before it; callers always pass the plugin.
T KitApiGet<T>(object api, string key) => (T)((Dictionary<string, object>)api)[key];

Type KitApiType(Assembly assembly, string simpleName)
{
    foreach (var ns in new[] { "FuckThisCulling", "FuckThisCulling.Raid", "FuckThisCulling.Diagnostics" })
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
    // The settings owner: Plugin.Settings (a PluginSettings) from WP1.1 on, else the plugin itself (aac2d6a keeps its ConfigEntry<T> fields there).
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
    // Start/Stop take the host the layout wants: the plugin in aac2d6a, the controller afterwards.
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
    // RuntimeMetrics.Stop takes (PluginSettings, HiZController) from WP1.1 on, (Plugin) at aac2d6a; each parameter is filled by type.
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
