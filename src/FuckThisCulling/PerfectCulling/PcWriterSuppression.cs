using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;

namespace FuckThisCulling.PerfectCulling;

// Adaptive cell/query/decode data stay native; only static geometry writers stop.
// RecomputeSwitchQueuesMT clears both queues before rebuilding at most one entry per bake group:
// it has no renderer writes and cannot accumulate queues while UpdateSwitchQueues is intercepted.
// Toggle also drives baked light/analytic/LOD eligibility: suppressing it preserves the existing handoff,
// while native light distance/frustum policy and ObservedCullingObject dynamic eligibility keep running.
internal static class PcWriterSuppression
{
    private const string HarmonyId = PluginInfo.Guid + ".pc-static-writers";
    private const BindingFlags Methods = BindingFlags.Public | BindingFlags.NonPublic |
                                         BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
    private static volatile bool _engaged;
    private static Harmony _harmony;
    private static object _owner;
    internal static bool IsInstalledBy(object owner) => _harmony != null && ReferenceEquals(_owner, owner);
    internal const string SuppressedWriters =
        "PerfectCullingCamera.CamPreCullOptimized, PerfectCullingCrossSceneSampler.UpdateScreenDistanceSwitchMT, " +
        "CullingGridContentSwitcher.LateUpdate/UpdateStaticObjectsSwitchQueue/UpdateStaticObjects, " +
        "PerfectCullingCrossSceneGroup.UpdateSwitchQueues, PerfectCullingBakeGroup.set_IsEnabled/Toggle/RuntimeSetForceRenderingOff, " +
        "PerfectCullingBakingBehaviour.ToggleAllRenderers, ScreenDistanceSwitcher.Show/EnableScreenDistanceSwitcher";

    internal static bool StaticWriterPrefix() => !_engaged;

    // Resolve every exact signature before installing anything. Unsupported layouts fail before ownership moves.
    internal static MethodInfo[] Targets()
    {
        // The decode callback and RuntimeUpdateVisibilitySetPackedMT are data-only, never intercepted.
        return new[]
        {
            Require(typeof(PerfectCullingCamera), "CamPreCullOptimized", false),
            Require(typeof(PerfectCullingCrossSceneSampler), "UpdateScreenDistanceSwitchMT", true),
            Require(typeof(CullingGridContentSwitcher), "LateUpdate", false),
            Require(typeof(CullingGridContentSwitcher), "UpdateStaticObjectsSwitchQueue", false),
            Require(typeof(CullingGridContentSwitcher), "UpdateStaticObjects", false),
            // Intercept callers as well as the aggressively-inlined bake-group leaves. A previously JITted
            // UpdateSwitchQueues/ToggleAllRenderers must not retain an inlined renderer writer.
            Require(typeof(PerfectCullingCrossSceneGroup), "UpdateSwitchQueues", false),
            Require(typeof(PerfectCullingBakeGroup), "set_IsEnabled", false, typeof(bool)),
            Require(typeof(PerfectCullingBakeGroup), "Toggle", false, typeof(bool)),
            Require(typeof(PerfectCullingBakeGroup), "RuntimeSetForceRenderingOff", false, typeof(bool)),
            Require(typeof(PerfectCullingBakingBehaviour), "ToggleAllRenderers", false, typeof(bool), typeof(bool)),
            Require(typeof(ScreenDistanceSwitcher), "Show", false, typeof(bool)),
            Require(typeof(ScreenDistanceSwitcher), "EnableScreenDistanceSwitcher", false, typeof(bool))
        };
    }

    // Exact-signature resolver shared with PcDecodeObserver's decode patch targets.
    internal static MethodInfo Require(Type type, string name, bool isStatic, params Type[] arguments)
    {
        var method = type.GetMethod(name, Methods, null, arguments, null);
        if (method == null || method.IsStatic != isStatic || method.ReturnType != typeof(void) || method.ContainsGenericParameters)
            throw new NotSupportedException("Unsupported PC writer: " + type.FullName + "." + name);
        return method;
    }

    // The gate that engaged is the owner: only it may release or report installation, as when each gate held its own Harmony handle.
    internal static void Engage(object owner)
    {
        if (owner == null)
            throw new ArgumentNullException(nameof(owner));
        if (_harmony != null && ReferenceEquals(_owner, owner))
            return;
        if (_engaged)
            throw new InvalidOperationException("PC static-writer interception already belongs to another gate.");
        var targets = Targets();
        _owner = owner;
        _harmony = new Harmony(HarmonyId);
        try
        {
            var prefix = new HarmonyMethod(typeof(PcWriterSuppression), nameof(StaticWriterPrefix)) { priority = Priority.First };
            foreach (var method in targets)
                _harmony.Patch(method, prefix: prefix);
            _engaged = true;
        }
        catch
        {
            Release(owner);
            throw;
        }
    }

    internal static void Release(object owner)
    {
        if (_harmony == null || !ReferenceEquals(_owner, owner))
            return;
        // Even an unpatch failure must leave vanilla behavior, never a permanent global suppression.
        _engaged = false;
        try
        {
            // Remove by owner: HarmonyX UnpatchSelf can remove another owner's shared callback.
            foreach (var method in new List<MethodBase>(_harmony.GetPatchedMethods()))
                _harmony.Unpatch(method, HarmonyPatchType.All, HarmonyId);
        }
        finally
        {
            _harmony = null;
            _owner = null;
        }
    }
}
