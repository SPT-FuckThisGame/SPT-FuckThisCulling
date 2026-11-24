using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT.Interactive;
using FuckThisCulling.PerfectCulling;
using HarmonyLib;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// Installs the Harmony hooks that restore or invalidate an owner's coverage before a loot, interactive-object, window or player lifecycle mutation and
/// report it again after. Hooks only restore/invalidate their instance owner; reinspection belongs to the engine queue.
/// </summary>
/// <remarks>
/// <para>
/// The patches belong to the Harmony id <c>PluginInfo.Guid + ".coverage"</c> and at most one instance exists at a time (a static guard); creating a second
/// one while the first is alive throws <see cref="InvalidOperationException"/>. Targets are found by reflection over the game assembly and installed in
/// slices (<see cref="InstallStep"/>); a target without a managed body or a missing method name throws <see cref="MissingMethodException"/> instead of
/// leaving a silent gap. Pre-hooks run at <c>Priority.First</c>. The names <c>Kill</c>, <c>OnReturnToPool</c>, <c>OnDestroy</c> and <c>Dispose</c> are
/// retire targets (pre-hook only, <c>retire</c> true); every other target gets a pre-hook and a post-hook, and the post-hook reports an initialization
/// for <c>Init</c> and <c>OnEnable</c>. Perfect Culling topology methods get a post-hook that records the mutation in <see cref="PcGeometryGate"/>.
/// </para>
/// <para>
/// Three modes decide what a hook does. Created by <see cref="Prepare"/> (no callbacks) it only journals the mutated owners and their subtree renderers
/// for <see cref="DrainChanged"/>. <see cref="Attach"/> switches to the active mode: the hooks call the callbacks and stop journaling, because the engine
/// has its own owner queue. <see cref="AttachHandoff"/> calls the callbacks and keeps journaling until the handoff has absorbed the journal.
/// Player-owned owners are filtered: they never enter coverage, and a player-owned item other than the player itself is only retired.
/// </para>
/// <para>
/// A hook never lets an exception escape into the patched game method: failures go to the failure callback, and a throwing failure callback is logged
/// once. Dispose unpatches only this owner's patches. Main thread only.
/// </para>
/// </remarks>
internal sealed class CoverageLifecycle : IDisposable
{
    private const string HarmonyId = PluginInfo.Guid + ".coverage";
    private const BindingFlags DeclaredMethods = BindingFlags.Instance | BindingFlags.Public |
                                                 BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private static CoverageLifecycle _instance;
    // Topology method names resolved at patch time, so the post-hook never reads MethodBase.Name per call. Cleared with the single instance.
    private static readonly Dictionary<MethodBase, string> TopologyNames = [];
    private Action<Component, bool> _beforeChange;
    private Action<Component, bool> _afterChange;
    private Action<Exception> _failure;
    private IEnumerator<KeyValuePair<MethodBase, bool>> _installation;
    private System.Collections.IEnumerator _resolution;
    private Dictionary<MethodBase, bool> _targets;
    private MethodInfo[] _topologyMethods;
    private int _topologyIndex;
    /// <summary>Count of journaled owner mutations (wraps on overflow); a consumer compares it with the value it last saw to learn the journal changed. Journaling modes only.</summary>
    internal int MutationGeneration { get; private set; }
    /// <summary>True once <see cref="InstallStep"/> has patched every target; false again after <see cref="Dispose"/>.</summary>
    internal bool Installed { get; private set; }
    private bool _handoff;
    private readonly HashSet<Component> _changedOwners = [];
    private readonly HashSet<MeshRenderer> _changedRenderers = [];
    private readonly HashSet<Component> _retiringOwners = [];
    /// <summary>True from an owner's pre-retire hook until its next <c>Init</c> or <c>OnEnable</c> post-hook, or until <see cref="Attach"/> clears the set.</summary>
    internal bool Retiring(Component owner) => _retiringOwners != null && _retiringOwners.Contains(owner);
    /// <summary>Owner mutations journaled since the last report; reset by <see cref="ClearMutationReport"/>.</summary>
    internal int AbsorbedMutations { get; private set; }
    /// <summary>Entries revalidated since the last mutation report; only <see cref="NoteRevalidated"/> raises it.</summary>
    internal int RevalidatedEntries { get; private set; }
    /// <summary>The <see cref="Describe"/> label of the first owner journaled since the last report; null when none.</summary>
    internal string MutationExample { get; private set; }
    // Written on every filtered hook, so a field behind a read-only view keeps the hook path a plain increment.
    private int _filteredPlayerEvents;
    private int _journalRendererScans;
    /// <summary>Hook calls ignored because the owner is player-owned, counted since construction.</summary>
    internal int FilteredPlayerEvents => _filteredPlayerEvents;
    /// <summary>Subtree scans the journal ran to collect renderers, counted since construction.</summary>
    internal int JournalRendererScans => _journalRendererScans;
    private readonly List<Transform> _journalStack = [];

    #region Owner classification

    // The owner whose player ancestry the current hook invocation or inspection already resolved. Main thread only; see OwnerScope.
    private static Component _scopedOwner;
    private static bool _scopedPlayer;

    /// <summary>
    /// Memoizes <see cref="PlayerOwner"/> for one owner while a single hook invocation or owner inspection runs, so its dispatch chain (filter, pre/post
    /// handler, owner gather, inspection) walks the hierarchy once instead of at every step. Disposing restores the enclosing scope, so scopes nest. The memo is
    /// never kept across invocations: a pickup reparents the owner between hooks.
    /// </summary>
    internal readonly struct OwnerScope : IDisposable
    {
        private readonly Component _previousOwner;
        private readonly bool _previousPlayer;

        internal OwnerScope(Component owner, bool player)
        {
            _previousOwner = _scopedOwner;
            _previousPlayer = _scopedPlayer;
            _scopedOwner = owner;
            _scopedPlayer = player;
        }

        /// <summary>Restores the scope that was active when this one was entered.</summary>
        public void Dispose()
        {
            _scopedOwner = _previousOwner;
            _scopedPlayer = _previousPlayer;
        }
    }

    /// <summary>Resolves <see cref="PlayerOwner"/> once for <paramref name="owner"/> (a hit on the enclosing scope costs nothing) and memoizes it until the returned scope is disposed.</summary>
    /// <param name="owner">The owner the invocation handles.</param>
    /// <returns>The scope; dispose it when the invocation ends, on every exit path.</returns>
    internal static OwnerScope EnterOwnerScope(Component owner) => new(owner, PlayerOwner(owner));

    /// <summary>
    /// True when <paramref name="owner"/> is the player or sits under one (inactive ancestors included). Players, bots and held or worn gear never enter coverage.
    /// Inside an <see cref="OwnerScope"/> for the same owner the memoized answer is returned.
    /// </summary>
    internal static bool PlayerOwner(Component owner)
    {
        if (owner == null)
            return false;
        if (ReferenceEquals(owner, _scopedOwner))
            return _scopedPlayer;
        return owner is EFT.Player || owner.GetComponentInParent<EFT.Player>(true) != null;
    }

    private bool FilterPlayer(Component owner)
    {
        if (!PlayerOwner(owner))
            return false;
        _filteredPlayerEvents++;
        // A pickup can reparent an already-owned world item before its next
        // hook. The registry retires bound membership only, without discovery.
        // Player Init/Dispose must never recursively inspect all equipment.
        if (owner is not EFT.Player)
            _beforeChange?.Invoke(owner, true);
        return true;
    }

    /// <summary>A diagnostic label of the form <c>Type: root/.../name</c>; <c>destroyed owner</c> when the owner is null or destroyed.</summary>
    internal static string Describe(Component owner)
    {
        if (owner == null)
            return "destroyed owner";
        string path = owner.name;
        for (var parent = owner.transform.parent; parent != null; parent = parent.parent)
            path = parent.name + "/" + path;
        return owner.GetType().Name + ": " + path;
    }

    #endregion

    #region Mutation report

    /// <summary>Resets <see cref="AbsorbedMutations"/>, <see cref="RevalidatedEntries"/> and <see cref="MutationExample"/>.</summary>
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

    /// <summary>
    /// Writes the absorbed and revalidated counts through <paramref name="host"/> and resets them, at most once per 10 s of real time (the first window
    /// starts at construction). Does nothing when the host is null or neither counter moved.
    /// </summary>
    /// <param name="host">The engine host that receives the report line.</param>
    internal void ReportMutations(IEngineHost host)
    {
        if (host == null || (AbsorbedMutations == 0 && RevalidatedEntries == 0) || Time.realtimeSinceStartupAsDouble < _nextMutationReport)
            return;
        _nextMutationReport = Time.realtimeSinceStartupAsDouble + 10;
        host.Report($"Hi-Z startup: absorbed {AbsorbedMutations} owner lifecycle mutations ({MutationExample ?? "previously journaled owners"}) in last 10 s; revalidated {RevalidatedEntries} entries");
        ClearMutationReport();
    }

    #endregion

    #region Installation

    private Harmony _harmony;

    /// <summary>
    /// Installs every hook synchronously; on any failure disposes the half-installed hooks and rethrows. Starts in the active mode.
    /// </summary>
    /// <param name="beforeChange">Pre-mutation callback <c>(owner, retire)</c>; a player-owned item other than the player itself arrives with <c>retire</c> true.</param>
    /// <param name="afterChange">Post-mutation callback <c>(owner, initialized)</c>, where <c>initialized</c> is true after <c>Init</c> or <c>OnEnable</c>.</param>
    /// <param name="failure">Receives every exception a hook caught instead of throwing it into the game method.</param>
    /// <exception cref="ArgumentNullException">A callback is null.</exception>
    /// <exception cref="InvalidOperationException">Another instance is still installed.</exception>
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

    /// <summary>
    /// Creates an instance that journals only: no callbacks, no hooks yet. The caller runs <see cref="InstallStep"/> until it returns false.
    /// </summary>
    /// <exception cref="InvalidOperationException">Another instance is still installed.</exception>
    internal static CoverageLifecycle Prepare() => new();

    private void BeginInstallation()
    {
        if (_instance != null)
            throw new InvalidOperationException("Coverage lifecycle hooks are already installed.");
        _harmony = new Harmony(HarmonyId);
        _instance = this;
    }

    /// <summary>
    /// Advances the installation by one slice: target discovery, one Harmony patch, or the topology target resolution. Returns false once everything is
    /// installed (<see cref="Installed"/>). Throws <see cref="MissingMethodException"/> when a target is missing or has no managed body.
    /// </summary>
    /// <returns>True while more slices remain.</returns>
    internal bool InstallStep()
    {
        if (Installed)
            return false;
        if (_targets == null)
        {
            _targets = [];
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
            // The postfix is chosen per target here, so a hook never reads the original method's name (a managed string per call).
            var postfix = target.Value ? null : new HarmonyMethod(typeof(CoverageLifecycle), target.Key.Name is "Init" or "OnEnable" ? nameof(AfterInitialization) : nameof(AfterMutation));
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
            TopologyNames[method] = method.Name;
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
            // The name was resolved at patch time; the fallback only covers a reflection handle that is not the patched one.
            PcGeometryGate.RecordTopologyMutation(__instance, TopologyNames.TryGetValue(__originalMethod, out string name) ? name : __originalMethod.Name);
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
            ["Awake","OnEnable"],
            ["Start","OnDestroy"],
            ["Awake","Start","InitializeGroup","InitializeRuntime","CreateRuntimeProxies","DeleteRuntimeProxies","OnDestroy"],
            ["Awake","RuntimeCacheValues","Initialize","PerformInitialSetup","OnDestroy"]
        };
        var targets = new List<MethodInfo>();
        for (int i = 0; i < types.Length; i++)
        {
            foreach (var method in types[i].GetMethods(DeclaredMethods))
            {
                if (names[i].Contains(method.Name))
                    targets.Add(method);
            }
        }

        return targets.ToArray();
    }

    #endregion

    #region Attachment and journal

    /// <summary>
    /// Switches to the active mode: hooks call the callbacks and stop journaling. Clears the journal and the retiring set, so journaled preparation
    /// mutations must have been drained before.
    /// </summary>
    /// <param name="before">Pre-mutation callback <c>(owner, retire)</c>.</param>
    /// <param name="after">Post-mutation callback <c>(owner, initialized)</c>.</param>
    /// <param name="failure">Receives every exception a hook caught.</param>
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

    /// <summary>
    /// Switches to the handoff mode: hooks call the callbacks and keep journaling. The journal and the retiring set stay intact, so the handoff can still
    /// drain what preparation journaled.
    /// </summary>
    /// <param name="before">Pre-mutation callback <c>(owner, retire)</c>.</param>
    /// <param name="after">Post-mutation callback <c>(owner, initialized)</c>.</param>
    /// <param name="failure">Receives every exception a hook caught.</param>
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
        MutationExample ??= Describe(owner);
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
                int childCount = node.childCount;
                for (int child = 0; child < childCount; child++)
                    _journalStack.Add(node.GetChild(child));
            }
        }
    }

    #endregion

    #region Target resolution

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
            ["ApplyNetPacket"],
            ["set_CurrentAngle","SetDoorState","InitializeSmoothOpenInteraction","SetInitialSyncState","SyncInteractState","OnEnable","OnReturnToPool","OnDestroy"],
            ["ProcessAngleAsShift","set_CurrentAngle"],
            ["KickOpen"],
            ["MakeHit","TryToBlowUp","Break","BreakByHit","BlowUp","UpdateMesh","CleanPieces"],
            ["Init","Dispose","OnDestroy"]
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
                {
                    foreach (var method in type.GetMethods(DeclaredMethods))
                    {
                        if (method.Name != name || method.IsAbstract)
                            continue;
                        if (method.GetMethodBody() == null)
                            throw new MissingMethodException(type.FullName, name + " (managed body required)");
                        targets[method] = name is "Kill" or "OnReturnToPool" or "OnDestroy" or "Dispose";
                    }
                }

                yield return null;
            }
        }
    }

    #endregion

    #region Hook callbacks

    private static void BeforeMutation(Component __instance) => _instance?.Before(__instance, false);

    private static void BeforeRetire(Component __instance) => _instance?.Before(__instance, true);

    private static void AfterMutation(Component __instance) => _instance?.After(__instance, false);

    private static void AfterInitialization(Component __instance) => _instance?.After(__instance, true);

    private void Before(Component owner, bool retire)
    {
        try
        {
            // One ancestry walk serves the filter, the owner callback and everything it calls.
            using var scope = EnterOwnerScope(owner);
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
            using var scope = EnterOwnerScope(owner);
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

    #endregion

    #region Teardown

    /// <summary>
    /// Unpatches this owner's patches from every patched method (other owners' patches on the same methods stay), clears the journal and releases the
    /// single-instance guard. Safe to call twice.
    /// </summary>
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
            {
                _instance = null;
                TopologyNames.Clear();
            }
        }
    }

    #endregion
}
