using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;
using UnityEngine.Rendering;
using static FuckThisCulling.PerfectCulling.PcGeometryGate;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Walks Perfect Culling's bake groups, switchers and external enabled-writers in budgeted steps and fills the gate's membership sets. The sets
/// belong to <see cref="PcGeometryGate"/>, which reads them on its surface; this collector is their only filler.
/// </summary>
internal sealed class PcTopologyCollector
{
    private readonly HashSet<Renderer> _owned;
    private readonly HashSet<Renderer> _proxies;
    private readonly List<ShadowLodGroup> _shadowGroups;
    private readonly HashSet<Renderer> _shadowLods;
    private readonly HashSet<Renderer> _details;
    // Renderers with enabled writers other than PC bake groups/FTC (windows manager, culling-object toggles,
    // GPU instancing). Hiding them with enabled=false would fight those writers, so they keep forceRenderingOff.
    private readonly HashSet<Renderer> _externalEnabledWriters;
    private readonly List<PerfectCullingBakeGroup> _preparedGroups;
    private readonly HashSet<CullingObject> _preparedLights;
    private static Type _gpuInstancerPrefabType;

    /// <summary>Binds the collector to the gate's membership sets.</summary>
    /// <param name="owned">Every PC-owned renderer.</param>
    /// <param name="proxies">The runtime proxy renderers.</param>
    /// <param name="shadowGroups">One entry per bake group and switcher.</param>
    /// <param name="shadowLods">The ShadowsOnly renderers that are not proxies.</param>
    /// <param name="details">The PC detail renderers.</param>
    /// <param name="externalEnabledWriters">Renderers with enabled writers other than PC's bake groups.</param>
    /// <param name="preparedGroups">The discovered bake groups.</param>
    /// <param name="preparedLights">The discovered PC light objects.</param>
    internal PcTopologyCollector(HashSet<Renderer> owned, HashSet<Renderer> proxies, List<ShadowLodGroup> shadowGroups, HashSet<Renderer> shadowLods,
        HashSet<Renderer> details, HashSet<Renderer> externalEnabledWriters, List<PerfectCullingBakeGroup> preparedGroups, HashSet<CullingObject> preparedLights)
    {
        _owned = owned;
        _proxies = proxies;
        _shadowGroups = shadowGroups;
        _shadowLods = shadowLods;
        _details = details;
        _externalEnabledWriters = externalEnabledWriters;
        _preparedGroups = preparedGroups;
        _preparedLights = preparedLights;
    }

    #region Membership collection

    /// <summary>Rebuilds every membership set from the given PC components, yielding between bounded steps. Throws on ambiguous detail/proxy ownership.</summary>
    /// <param name="groups">The cross-scene group components.</param>
    /// <param name="switchers">The distance switchers.</param>
    /// <param name="layout">The PC reflection layout.</param>
    internal IEnumerator CollectSteps(PerfectCullingCrossSceneGroup[] groups, ScreenDistanceSwitcher[] switchers, PcLayout layout)
    {
        _owned.Clear();
        _proxies.Clear();
        _details.Clear();
        _externalEnabledWriters.Clear();
        _shadowGroups.Clear();
        _shadowLods.Clear();
        _preparedGroups.Clear();
        _preparedLights.Clear();
        // Fill before any detail is added: a detail is never visible to CanDisable without its writer set.
        var external = CollectExternalEnabledWritersSteps();
        while (external.MoveNext())
            yield return null;
        var collected = new HashSet<PerfectCullingBakeGroup>();
        foreach (var component in groups)
        {
            if (!SceneObject(component))
                continue;
            foreach (var group in component.bakeGroups ?? [])
            {
                if (group == null || !collected.Add(group))
                    continue;
                _preparedGroups.Add(group);
                if (MapComponent(component))
                    RegisterMapGroup(group);
                foreach (var light in group.cullingLightObjects ?? [])
                {
                    if ((light is CullingLightObject || light is CullingAdvancedLightObject) && SceneObject(light))
                        _preparedLights.Add(light);
                    yield return null;
                }
                var shadowGroup = new ShadowLodGroup();
                _shadowGroups.Add(shadowGroup);
                foreach (var renderer in group.renderers ?? [])
                {
                    AddGroupRenderer(renderer, shadowGroup);
                    yield return null;
                }

                foreach (var item in group.RuntimeGroupData ?? [])
                {
                    AddGroupRenderer(item.Renderer, shadowGroup);
                    yield return null;
                }

                foreach (var renderer in group.runtimeProxies ?? [])
                {
                    AddProxy(renderer);
                    yield return null;
                }
                yield return null;
            }
        }
        var children = new HashSet<Renderer>();
        foreach (var switcher in switchers)
        {
            if (!SceneObject(switcher))
                continue;
            var group = new ShadowLodGroup(true);
            _shadowGroups.Add(group);
            foreach (var renderer in (Renderer[])layout.SwitcherRenderers.GetValue(switcher) ?? [])
            {
                AddProxy(renderer);
                yield return null;
            }
            foreach (var renderer in switcher.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (SceneObject(renderer))
                {
                    _owned.Add(renderer);
                    children.Add(renderer);
                    if (renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                        group.AddShadow(renderer);
                    else
                        group.AddDetail(renderer);
                }
                yield return null;
            }
        }
        foreach (var renderer in children)
        {
            if (renderer != null && !_proxies.Contains(renderer) && renderer.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
                _details.Add(renderer);
            yield return null;
        }
        foreach (var group in _shadowGroups)
        {
            foreach (var renderer in group.Details.ToArray())
            {
                if (_proxies.Contains(renderer))
                    group.RemoveDetail(renderer);
                yield return null;
            }
            foreach (var renderer in group.Shadows.ToArray())
            {
                if (_proxies.Contains(renderer))
                    group.RemoveShadow(renderer);
                else
                    _shadowLods.Add(renderer);
                yield return null;
            }
        }
        int overlaps = 0;
        foreach (var renderer in _details)
        {
            if (_proxies.Contains(renderer))
                overlaps++;
            yield return null;
        }
        if (overlaps != 0)
            throw new InvalidOperationException("Ambiguous PC detail/proxy ownership: " + overlaps);
    }

    private void AddGroupRenderer(Renderer renderer, ShadowLodGroup group)
    {
        if (!SceneObject(renderer))
            return;
        _owned.Add(renderer);
        if (renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
        {
            group.AddShadow(renderer);
        }
        else
        {
            _details.Add(renderer);
            group.AddDetail(renderer);
        }
    }

    private void AddProxy(Renderer renderer)
    {
        if (!SceneObject(renderer))
            return;
        _owned.Add(renderer);
        _proxies.Add(renderer);
    }

    #endregion

    #region External enabled writers

    private static Type GpuInstancerPrefabType()
    {
        if (_gpuInstancerPrefabType != null)
            return _gpuInstancerPrefabType;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                var type = assembly.GetType("GPUInstancer.GPUInstancerPrefab", false);
                if (type != null)
                    return _gpuInstancerPrefabType = type;
            }
            catch (Exception error)
            {
                // An unreadable assembly cannot hold the type we need; keep probing the rest.
                Log.InfoOnce("pc-gpu-instancer-probe", "GPU Instancer type probe skipped an unreadable assembly (" +
                    assembly.FullName + ": " + error.GetType().Name + "); other assemblies are still probed.");
            }
        }

        return null;
    }

    // Windows manager, CullingObject component/GameObject toggles and GPU-instanced prefabs write enabled/active
    // state outside PC's bake groups, so those renderers are never hidden through enabled.
    private IEnumerator CollectExternalEnabledWritersSteps()
    {
        var buffer = new List<Renderer>();
        foreach (var meshes in Resources.FindObjectsOfTypeAll<PerfectCullingCrossSceneContentMeshes>())
        {
            if (SceneObject(meshes))
            {
                foreach (var renderer in meshes.Windows ?? [])
                {
                    if (SceneObject(renderer))
                        _externalEnabledWriters.Add(renderer);
                }
            }

            yield return null;
        }
        foreach (var culling in Resources.FindObjectsOfTypeAll<CullingObject>())
        {
            if (SceneObject(culling))
            {
                if (culling._componentsToTurnOff != null)
                {
                    foreach (var component in culling._componentsToTurnOff)
                    {
                        if (component is Renderer renderer && SceneObject(renderer))
                            _externalEnabledWriters.Add(renderer);
                    }
                }

                if (culling._gameObjectsToTurnOff != null)
                {
                    foreach (var target in culling._gameObjectsToTurnOff)
                    {
                        if (target == null)
                            continue;
                        target.GetComponentsInChildren<Renderer>(true, buffer);
                        foreach (var renderer in buffer)
                        {
                            if (SceneObject(renderer))
                                _externalEnabledWriters.Add(renderer);
                        }

                        yield return null;
                    }
                }
            }
            yield return null;
        }
        // DisablerCullingObjectBase has no lists; DisablerCullingObject (its only subclass with them) toggles the same way.
        foreach (var disabler in Resources.FindObjectsOfTypeAll<DisablerCullingObject>())
        {
            if (SceneObject(disabler))
            {
                if (disabler._componentsToTurnOff != null)
                {
                    foreach (var component in disabler._componentsToTurnOff)
                    {
                        if (component is Renderer renderer && SceneObject(renderer))
                            _externalEnabledWriters.Add(renderer);
                    }
                }

                if (disabler._compsToTurnOffWhoIgnoreInversedColliders != null)
                {
                    foreach (var component in disabler._compsToTurnOffWhoIgnoreInversedColliders)
                    {
                        if (component is Renderer renderer && SceneObject(renderer))
                            _externalEnabledWriters.Add(renderer);
                    }
                }

                if (disabler._gameObjectsToTurnOff != null)
                {
                    foreach (var target in disabler._gameObjectsToTurnOff)
                    {
                        if (target == null)
                            continue;
                        target.GetComponentsInChildren<Renderer>(true, buffer);
                        foreach (var renderer in buffer)
                        {
                            if (SceneObject(renderer))
                                _externalEnabledWriters.Add(renderer);
                        }

                        yield return null;
                    }
                }
            }
            yield return null;
        }
        var prefabType = GpuInstancerPrefabType();
        if (prefabType == null)
            yield break;
        foreach (var item in Resources.FindObjectsOfTypeAll(prefabType))
        {
            if (item is Component prefab && SceneObject(prefab))
            {
                prefab.GetComponentsInChildren<Renderer>(true, buffer);
                foreach (var renderer in buffer)
                {
                    if (SceneObject(renderer))
                        _externalEnabledWriters.Add(renderer);
                }
            }
            yield return null;
        }
    }

    #endregion
}
