using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using Unity.Jobs;
using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

// Reflection layout of Perfect Culling's private worker/visibility fields. A new instance is built for every TopologyGeneration.
internal sealed class PcLayout
{
    internal const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic |
                                         BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    // The one lookup of the sampler's recompute job. Null when the field is missing: a layout instance then fails in RequireField,
    // while readers that tolerate a missing field (the decode observer's StopObserving) skip it.
    internal static readonly FieldInfo RecomputeVisibilityJobField =
        typeof(PerfectCullingCrossSceneSampler).GetField("_recomputeVisibilityJobHandle", Fields);

    internal static class NativeLightLayout
    {
        internal static readonly FieldInfo Worker = RequireField(typeof(CullingObject), "_setComponentsEnabledWorker", typeof(IEnumerator));
    }

    internal readonly FieldInfo Threads = RequireField(typeof(PerfectCullingCrossSceneSampler), "_workThreads", typeof(Thread[]));
    internal readonly FieldInfo AdaptiveTask = RequireField(typeof(PerfectCullingCrossSceneSampler), "_adaptiveGridUpdateTask", typeof(Task));
    internal readonly FieldInfo CameraJob = RequireField(typeof(PerfectCullingCamera), "lastJobHandle", typeof(JobHandle?));
    internal readonly FieldInfo WorkerJob = RequireField(typeof(PerfectCullingCrossSceneSampler), "_lastWorkerJob", typeof(JobHandle?));
    internal readonly FieldInfo RecomputeJob = RequireField(RecomputeVisibilityJobField, typeof(PerfectCullingCrossSceneSampler), "_recomputeVisibilityJobHandle", typeof(JobHandle));
    internal readonly FieldInfo Content = RequireField(typeof(PerfectCullingCrossSceneSampler), "_cullingGridContentSwitcher", typeof(CullingGridContentSwitcher), true);
    internal readonly FieldInfo DynamicJob = RequireField(typeof(CullingGridContentSwitcher), "_dynamicVisibilityUpdateJobHandle", typeof(JobHandle));
    internal readonly FieldInfo StaticJob = RequireField(typeof(CullingGridContentSwitcher), "_staticVisibilityJobUpdateHandle", typeof(JobHandle));
    internal readonly FieldInfo SwitcherRenderers = RequireField(typeof(ScreenDistanceSwitcher), "_runtimeRenderers", typeof(Renderer[]));
    internal readonly FieldInfo SwitcherDelegates = RequireField(typeof(ScreenDistanceSwitcher), "_runtimeDelegates", typeof(IBakedLODDelegate[]));
    internal readonly FieldInfo GroupCounter = RequireField(typeof(PerfectCullingCrossSceneGroup), "int_0", typeof(int));
    internal readonly FieldInfo VisibilityLock = RequireField(typeof(PerfectCullingCrossSceneGroup), "lockUpdateVisibilityQueues", typeof(object));
    private Func<PerfectCullingCrossSceneGroup, int> _groupCounterAccessor;
    // Compiled lazily, once per Layout. PrepareTopology builds a new Layout for every TopologyGeneration, so the accessor never
    // outlives it. FieldInfo.GetValue would box an Int32 per read.
    internal Func<PerfectCullingCrossSceneGroup, int> GroupCounterAccessor => _groupCounterAccessor ??= PcGeometryGate.CompileGroupCounter(GroupCounter);

    internal PcLayout()
    {
        // A new job/thread/task field means this gate no longer proves all writers are drained.
        RequireWorkerLayout(typeof(PerfectCullingCamera), CameraJob);
        RequireWorkerLayout(typeof(PerfectCullingCrossSceneSampler), Threads, AdaptiveTask, WorkerJob, RecomputeJob);
        RequireWorkerLayout(typeof(CullingGridContentSwitcher), DynamicJob, StaticJob);
    }

    private static FieldInfo RequireField(Type type, string name, Type valueType, bool isStatic = false)
        => RequireField(type.GetField(name, Fields), type, name, valueType, isStatic);

    private static FieldInfo RequireField(FieldInfo field, Type type, string name, Type valueType, bool isStatic = false)
    {
        if (field == null || field.FieldType != valueType || field.IsStatic != isStatic)
            throw new NotSupportedException("Unsupported PC layout: " + type.FullName + "." + name);
        return field;
    }

    private static void RequireWorkerLayout(Type type, params FieldInfo[] expected)
    {
        foreach (var field in type.GetFields(Fields))
        {
            var t = field.FieldType;
            bool worker = t == typeof(JobHandle) || t == typeof(JobHandle?) ||
                          typeof(Task).IsAssignableFrom(t) || t == typeof(Thread) || t == typeof(Thread[]);
            if (worker && !expected.Contains(field))
                throw new NotSupportedException("Unknown PC worker field: " + type.FullName + "." + field.Name);
        }
    }
}
