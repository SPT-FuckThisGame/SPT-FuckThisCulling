using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Static suppression of Perfect Culling's own static-geometry renderer writers, installed as one Harmony prefix set while a gate is engaged.
/// Adaptive cell/query/decode data stay native; only static geometry writers stop.
/// </summary>
/// <remarks>
/// <c>RecomputeSwitchQueuesMT</c> clears both queues before rebuilding at most one entry per bake group:
/// it has no renderer writes and cannot accumulate queues while <c>UpdateSwitchQueues</c> is intercepted.
/// Toggle also drives baked light/analytic/LOD eligibility: suppressing it preserves the existing handoff, while <see cref="PcLightEligibility"/> and
/// <see cref="PcAnalyticEligibility"/> follow the decode, and native light distance/frustum policy and <c>ObservedCullingObject</c> dynamic eligibility keep running.
/// The gate that engaged is the owner and the only one that may release or report installation. State is static and main-thread only.
/// </remarks>
internal static class PcWriterSuppression
{
    private const string HarmonyId = PluginInfo.Guid + ".pc-static-writers";
    private const BindingFlags Methods = BindingFlags.Public | BindingFlags.NonPublic |
                                         BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
    private static volatile bool _engaged;
    private static Harmony _harmony;
    private static object _owner;
    /// <summary>Whether the given gate is the one that engaged and still holds the patches.</summary>
    /// <param name="owner">The gate asking.</param>
    internal static bool IsInstalledBy(object owner) => _harmony != null && ReferenceEquals(_owner, owner);

    /// <summary>Human-readable list of the intercepted writers (mirrors <see cref="Targets"/>), written to the debug log when the gate engages.</summary>
    internal const string SuppressedWriters =
        "PerfectCullingCamera.CamPreCullOptimized, PerfectCullingCrossSceneSampler.UpdateScreenDistanceSwitchMT, " +
        "CullingGridContentSwitcher.LateUpdate/UpdateStaticObjectsSwitchQueue/UpdateStaticObjects, " +
        "PerfectCullingCrossSceneGroup.UpdateSwitchQueues, PerfectCullingBakeGroup.set_IsEnabled/Toggle/RuntimeSetForceRenderingOff, " +
        "PerfectCullingBakingBehaviour.ToggleAllRenderers, ScreenDistanceSwitcher.Show/EnableScreenDistanceSwitcher";

    /// <summary>The Harmony prefix on every target: returns false (skipping the Perfect Culling writer) while suppression is engaged.</summary>
    internal static bool StaticWriterPrefix() => !_engaged;

    /// <summary>
    /// Resolves every writer to intercept by exact signature before anything is installed, so an unsupported layout fails before ownership moves.
    /// </summary>
    /// <returns>The writers listed by <see cref="SuppressedWriters"/>.</returns>
    /// <exception cref="NotSupportedException">A writer is missing or has an unexpected signature.</exception>
    internal static MethodInfo[] Targets()
    {
        // The decode callback and RuntimeUpdateVisibilitySetPackedMT are data-only, never intercepted.
        return
        [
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
        ];
    }

    /// <summary>Exact-signature resolver, shared with <see cref="PcDecodeObserver"/>'s decode patch targets.</summary>
    /// <param name="type">The declaring type.</param>
    /// <param name="name">The method name.</param>
    /// <param name="isStatic">Whether the method must be static.</param>
    /// <param name="arguments">The exact parameter types.</param>
    /// <returns>The non-generic <c>void</c> method.</returns>
    /// <exception cref="NotSupportedException">No such method, or its static-ness, return type or genericity differs.</exception>
    internal static MethodInfo Require(Type type, string name, bool isStatic, params Type[] arguments)
    {
        var method = type.GetMethod(name, Methods, null, arguments, null);
        if (method == null || method.IsStatic != isStatic || method.ReturnType != typeof(void) || method.ContainsGenericParameters)
            throw new NotSupportedException("Unsupported PC writer: " + type.FullName + "." + name);
        return method;
    }

    /// <summary>
    /// Installs the prefixes on every target and starts suppressing the writers. The gate that engaged is the owner: only it may release or report
    /// installation, as when each gate held its own Harmony handle. A failed install is released before the exception propagates.
    /// </summary>
    /// <param name="owner">The engaging gate; never null.</param>
    /// <exception cref="InvalidOperationException">Another gate already owns the interception.</exception>
    /// <exception cref="NotSupportedException">A target cannot be resolved.</exception>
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

    /// <summary>
    /// Stops suppressing and removes this owner's patches. A no-op for any gate other than the owner. Even an unpatch failure leaves vanilla
    /// behavior, never a permanent global suppression.
    /// </summary>
    /// <param name="owner">The gate that engaged.</param>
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
