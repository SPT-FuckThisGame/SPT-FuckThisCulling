using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT.Interactive;
using FuckThisCulling.PerfectCulling;
using HarmonyLib;
using UnityEngine;

namespace FuckThisCulling.Engine;

// Hooks only restore/invalidate their instance owner. Reinspection belongs to the engine queue.
internal sealed class CoverageLifecycle : IDisposable
{
    private const string HarmonyId = PluginInfo.Guid + ".coverage";
    private const BindingFlags DeclaredMethods = BindingFlags.Instance | BindingFlags.Public |
                                                 BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private static CoverageLifecycle _instance;
    private Action<Component, bool> _beforeChange;
    private Action<Component, bool> _afterChange;
    private Action<Exception> _failure;
    private IEnumerator<KeyValuePair<MethodBase, bool>> _installation;
    private System.Collections.IEnumerator _resolution;
    private Dictionary<MethodBase, bool> _targets;
    private MethodInfo[] _topologyMethods;
    private int _topologyIndex;
    internal int MutationGeneration { get; private set; }
    internal bool Installed { get; private set; }
    private bool _handoff;
    private readonly HashSet<Component> _changedOwners = new HashSet<Component>();
    private readonly HashSet<MeshRenderer> _changedRenderers = new HashSet<MeshRenderer>();
    private readonly HashSet<Component> _retiringOwners = new HashSet<Component>();
    internal bool Retiring(Component owner) => _retiringOwners != null && _retiringOwners.Contains(owner);
    internal int AbsorbedMutations { get; private set; }
    /// <summary>Entries revalidated since the last mutation report; only <see cref="NoteRevalidated"/> raises it.</summary>
    internal int RevalidatedEntries { get; private set; }
    internal string MutationExample { get; private set; }
    // Written on every filtered hook, so a field behind a read-only view keeps the hook path a plain increment.
    private int _filteredPlayerEvents;
    private int _journalRendererScans;
    internal int FilteredPlayerEvents => _filteredPlayerEvents;
    internal int JournalRendererScans => _journalRendererScans;
    private readonly List<Transform> _journalStack = new List<Transform>();

    internal static bool PlayerOwner(Component owner) => owner != null && (owner is EFT.Player || owner.GetComponentInParent<EFT.Player>(true) != null);

    private bool FilterPlayer(Component owner)
    {
        if (!PlayerOwner(owner))
            return false;
        _filteredPlayerEvents++;
        // A pickup can reparent an already-owned world item before its next
        // hook. The registry retires bound membership only, without discovery.
        // Player Init/Dispose must never recursively inspect all equipment.
        if (!(owner is EFT.Player))
            _beforeChange?.Invoke(owner, true);
        return true;
    }

    internal static string Describe(Component owner)
    {
        if (owner == null)
            return "destroyed owner";
        string path = owner.name;
        for (var parent = owner.transform.parent; parent != null; parent = parent.parent)
            path = parent.name + "/" + path;
        return owner.GetType().Name + ": " + path;
    }

    internal void ClearMutationReport()
    {
        AbsorbedMutations = 0;
        RevalidatedEntries = 0;
        MutationExample = null;
    }

    /// <summary>
    /// Moves the journaled owners and renderers into caller-owned lists (appended; the lists are not cleared first) and empties the journal.
    /// The journal storage never leaves this class, so callers iterate their own copies while hooks keep journaling.
    /// </summary>
    /// <param name="owners">Receives the owners journaled since the last drain or attach.</param>
    /// <param name="renderers">Receives the renderers of those owners' subtrees.</param>
    internal void DrainChanged(List<Component> owners, List<MeshRenderer> renderers)
    {
        owners.AddRange(_changedOwners);
        renderers.AddRange(_changedRenderers);
        _changedOwners.Clear();
        _changedRenderers.Clear();
    }

    /// <summary>Counts one journaled entry that the caller revalidated; reported and reset by <see cref="ReportMutations"/>.</summary>
    internal void NoteRevalidated() => RevalidatedEntries++;

    private double _nextMutationReport = Time.realtimeSinceStartupAsDouble + 10;

    internal void ReportMutations(IEngineHost host)
    {
        if (host == null || (AbsorbedMutations == 0 && RevalidatedEntries == 0) || Time.realtimeSinceStartupAsDouble < _nextMutationReport)
            return;
        _nextMutationReport = Time.realtimeSinceStartupAsDouble + 10;
        host.Report($"Hi-Z startup: absorbed {AbsorbedMutations} owner lifecycle mutations ({MutationExample ?? "previously journaled owners"}) in last 10 s; revalidated {RevalidatedEntries} entries");
        ClearMutationReport();
    }

    private Harmony _harmony;

    internal CoverageLifecycle(
        Action<Component, bool> beforeChange,
        Action<Component, bool> afterChange,
        Action<Exception> failure)
    {
        _beforeChange = beforeChange ?? throw new ArgumentNullException(nameof(beforeChange));
        _afterChange = afterChange ?? throw new ArgumentNullException(nameof(afterChange));
        _failure = failure ?? throw new ArgumentNullException(nameof(failure));
        BeginInstallation();
        try
        {
            while (InstallStep())
            {
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private CoverageLifecycle()
    {
        BeginInstallation();
    }

    internal static CoverageLifecycle Prepare() => new CoverageLifecycle();

    private void BeginInstallation()
    {
        if (_instance != null)
            throw new InvalidOperationException("Coverage lifecycle hooks are already installed.");
        _harmony = new Harmony(HarmonyId);
        _instance = this;
    }

    internal bool InstallStep()
    {
        if (Installed)
            return false;
        if (_targets == null)
        {
            _targets = new Dictionary<MethodBase, bool>();
            _resolution = ResolveTargetSteps(_targets);
            return true;
        }
        if (_resolution != null)
        {
            if (_resolution.MoveNext())
                return true;
            (_resolution as IDisposable)?.Dispose();
            _resolution = null;
            _installation = _targets.GetEnumerator();
            return true;
        }
        if (_installation != null && _installation.MoveNext())
        {
            var target = _installation.Current;
            var prefix = new HarmonyMethod(typeof(CoverageLifecycle), target.Value ? nameof(BeforeRetire) : nameof(BeforeMutation)) { priority = Priority.First };
            var postfix = target.Value ? null : new HarmonyMethod(typeof(CoverageLifecycle), nameof(AfterMutation));
            _harmony.Patch(target.Key, prefix: prefix, postfix: postfix);
            return true;
        }
        if (_installation != null)
        {
            _installation.Dispose();
            _installation = null;
            _topologyMethods = ResolveTopologyTargets();
            return true;
        }
        if (_topologyIndex < _topologyMethods.Length)
        {
            var method = _topologyMethods[_topologyIndex++];
            _harmony.Patch(method, postfix: new HarmonyMethod(typeof(CoverageLifecycle), nameof(OnTopologyMutation)));
            return true;
        }
        Installed = true;
        return false;
    }

    private static void OnTopologyMutation(object __instance, MethodBase __originalMethod)
    {
        try
        {
            PcGeometryGate.RecordTopologyMutation(__instance, __originalMethod.Name);
        }
        catch (Exception error)
        {
            _instance?.ReportFailure(error);
        }
    }

    private static MethodInfo[] ResolveTopologyTargets()
    {
        var types = new[]
        {
            typeof(Koenigz.PerfectCulling.PerfectCullingBakeGroup),
            typeof(Koenigz.PerfectCulling.PerfectCullingCamera),
            typeof(Koenigz.PerfectCulling.EFT.PerfectCullingCrossSceneSampler),
            typeof(Koenigz.PerfectCulling.EFT.PerfectCullingCrossSceneGroup),
            typeof(Koenigz.PerfectCulling.EFT.ScreenDistanceSwitcher)
        };
        var names = new[]
        {
            new[]{"Init","PushRuntimeGroupContent","PushRuntimeRenderer","PopRuntimeGroupContent","PopRuntimeRenderer","CreateRuntimeProxies","DeleteRuntimeProxies"},
            new[]{"Awake","OnEnable"},
            new[]{"Start","OnDestroy"},
            new[]{"Awake","Start","InitializeGroup","InitializeRuntime","CreateRuntimeProxies","DeleteRuntimeProxies","OnDestroy"},
            new[]{"Awake","RuntimeCacheValues","Initialize","PerformInitialSetup","OnDestroy"}
        };
        var targets = new List<MethodInfo>();
        for (int i = 0; i < types.Length; i++)
            foreach (var method in types[i].GetMethods(DeclaredMethods))
                if (names[i].Contains(method.Name))
                    targets.Add(method);
        return targets.ToArray();
    }

    internal void Attach(Action<Component, bool> before, Action<Component, bool> after, Action<Exception> failure)
    {
        _handoff = false;
        _beforeChange = before;
        _afterChange = after;
        _failure = failure;
        _changedOwners.Clear();
        _changedRenderers.Clear();
        _retiringOwners?.Clear();
    }

    internal void AttachHandoff(Action<Component, bool> before, Action<Component, bool> after, Action<Exception> failure)
    {
        _handoff = true;
        _beforeChange = before;
        _afterChange = after;
        _failure = failure;
    }

    private void Journal(Component owner, bool capture = false)
    {
        if (_beforeChange != null && !_handoff)
            return; // Active mode uses the existing owner queue.
        unchecked
        {
            MutationGeneration++;
        }
        AbsorbedMutations++;
        if (MutationExample == null)
            MutationExample = Describe(owner);
        if (owner == null)
            return;
        bool first = _changedOwners.Add(owner);
        if (first || capture)
        {
            _journalRendererScans++;
            _journalStack.Clear();
            _journalStack.Add(owner.transform);
            while (_journalStack.Count > 0)
            {
                int last = _journalStack.Count - 1;
                var node = _journalStack[last];
                _journalStack.RemoveAt(last);
                if (node == null || node.GetComponent<EFT.Player>() != null)
                    continue;
                var renderer = node.GetComponent<MeshRenderer>();
                if (renderer != null)
                    _changedRenderers.Add(renderer);
                for (int child = 0; child < node.childCount; child++)
                    _journalStack.Add(node.GetChild(child));
            }
        }
    }

    private static System.Collections.IEnumerator ResolveTargetSteps(Dictionary<MethodBase, bool> result)
    {
        var types = typeof(LootItem).Assembly.GetTypes();
        yield return null;
        var roots = new[] { typeof(LootItem), typeof(ObservedLootItem), typeof(WorldInteractiveObject), typeof(SlidingDoor), typeof(Door), typeof(WindowBreaker), typeof(EFT.Player) };
        var families = new[]
        {
            new[]
            {
                "Init", "StartPhysics", "StopPhysics", "OnRigidbodyStopped", "CacheComponents", "AddCacheComponents", "RemoveCacheComponents",
                "SetItemAndRigidbody", "Board", "GetOff", "SetShift", "ResetShift", "DisableShadow", "RestoreShadows", "MakeVisible", "Kill", "OnReturnToPool",
            },
            new[]{"ApplyNetPacket"},
            new[]{"set_CurrentAngle","SetDoorState","InitializeSmoothOpenInteraction","SetInitialSyncState","SyncInteractState","OnEnable","OnReturnToPool","OnDestroy"},
            new[]{"ProcessAngleAsShift","set_CurrentAngle"},
            new[]{"KickOpen"},
            new[]{"MakeHit","TryToBlowUp","Break","BreakByHit","BlowUp","UpdateMesh","CleanPieces"},
            new[]{"Init","Dispose","OnDestroy"}
        };
        for (int i = 0; i < roots.Length; i++)
        {
            var work = AddFamilySteps(result, types, roots[i], families[i]);
            while (work.MoveNext())
                yield return null;
        }
    }

    private static System.Collections.IEnumerator AddFamilySteps(Dictionary<MethodBase, bool> targets, Type[] types, Type root, string[] names)
    {
        foreach (var name in names)
        {
            var core = root.GetMethods(DeclaredMethods).Where(m => m.Name == name).ToArray();
            if (core.Length == 0 || core.Any(m => m.IsAbstract || m.GetMethodBody() == null))
                throw new MissingMethodException(root.FullName, name);
            yield return null;
            foreach (var type in types)
            {
                if (root.IsAssignableFrom(type))
                    foreach (var method in type.GetMethods(DeclaredMethods))
                    {
                        if (method.Name != name || method.IsAbstract)
                            continue;
                        if (method.GetMethodBody() == null)
                            throw new MissingMethodException(type.FullName, name + " (managed body required)");
                        targets[method] = name == "Kill" || name == "OnReturnToPool" || name == "OnDestroy" || name == "Dispose";
                    }
                yield return null;
            }
        }
    }

    private static void BeforeMutation(Component __instance) => _instance?.Before(__instance, false);

    private static void BeforeRetire(Component __instance) => _instance?.Before(__instance, true);

    private static void AfterMutation(Component __instance, MethodBase __originalMethod) =>
        _instance?.After(__instance, __originalMethod.Name == "Init" || __originalMethod.Name == "OnEnable");

    private void Before(Component owner, bool retire)
    {
        try
        {
            if (FilterPlayer(owner))
                return;
            if (owner is LootItem && _retiringOwners.Contains(owner))
                return;
            if (retire)
                _retiringOwners?.Add(owner);
            Journal(owner);
            _beforeChange?.Invoke(owner, retire);
        }
        catch (Exception error)
        {
            ReportFailure(error);
        }
    }

    private void After(Component owner, bool initialized)
    {
        try
        {
            if (FilterPlayer(owner))
                return;
            if (!initialized && owner is LootItem && _retiringOwners.Contains(owner))
                return;
            if (initialized)
                _retiringOwners?.Remove(owner);
            Journal(owner, initialized);
            _afterChange?.Invoke(owner, initialized);
        }
        catch (Exception error)
        {
            ReportFailure(error);
        }
    }

    private void ReportFailure(Exception error)
    {
        // A fail-open handler must never turn a coverage failure into a failed game operation.
        try
        {
            _failure?.Invoke(error);
        }
        catch (Exception handlerError)
        {
            Log.WarningOnce("coverage.failure-handler", "Coverage failure handler threw while reporting another failure: " + handlerError.Message);
        }
    }

    public void Dispose()
    {
        if (_harmony == null)
            return;
        try
        {
            // HarmonyX's UnpatchSelf removes by patch MethodInfo after filtering
            // owners. Remove by owner on each original instead, preserving other
            // owners even when they use the same callback. This also covers a
            // Patch() that registered its entries before throwing.
            foreach (var method in _harmony.GetPatchedMethods())
                _harmony.Unpatch(method, HarmonyPatchType.All, HarmonyId);
        }
        finally
        {
            _harmony = null;
            _installation?.Dispose();
            _installation = null;
            _changedOwners.Clear();
            _changedRenderers.Clear();
            _retiringOwners?.Clear();
            _journalStack.Clear();
            (_resolution as IDisposable)?.Dispose();
            _resolution = null;
            _targets = null;
            _topologyMethods = null;
            Installed = false;
            _beforeChange = null;
            _afterChange = null;
            _failure = null;
            if (ReferenceEquals(_instance, this))
                _instance = null;
        }
    }
}
