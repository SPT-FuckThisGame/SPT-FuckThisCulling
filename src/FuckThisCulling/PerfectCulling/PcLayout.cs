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

/// <summary>
/// Reflection layout of Perfect Culling's private worker/visibility fields, resolved once and validated at construction.
/// </summary>
/// <remarks>
/// A new instance is built for every topology generation, so compiled accessors never outlive it. The field names are Perfect Culling
/// members resolved by reflection: they are contracts with that assembly and fail the gate as unsupported when they change.
/// </remarks>
internal sealed class PcLayout
{
    /// <summary>Binding flags that reach every member declared on a Perfect Culling type, public or not, instance or static.</summary>
    internal const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic |
                                         BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>
    /// The one lookup of the sampler's recompute job. Null when the field is missing: a layout instance then fails in <c>RequireField</c>,
    /// while readers that tolerate a missing field (the decode observer's <c>StopObserving</c>) skip it.
    /// </summary>
    internal static readonly FieldInfo RecomputeVisibilityJobField =
        typeof(PerfectCullingCrossSceneSampler).GetField("_recomputeVisibilityJobHandle", Fields);

    /// <summary>Reflection layout of the native light eligibility worker. Static: resolved on first access, which the gate forces during preparation so an unsupported layout fails there.</summary>
    internal static class NativeLightLayout
    {
        /// <summary>Perfect Culling's pending <see cref="IEnumerator"/> that applies a light's component enabled state; drained before the gate writes or restores that light.</summary>
        internal static readonly FieldInfo Worker = RequireField(typeof(CullingObject), "_setComponentsEnabledWorker", typeof(IEnumerator));
    }

    /// <summary>The sampler's legacy worker threads. Live threads make the reversible gate refuse.</summary>
    internal readonly FieldInfo Threads = RequireField(typeof(PerfectCullingCrossSceneSampler), "_workThreads", typeof(Thread[]));
    /// <summary>The sampler's pending adaptive-grid update task, which must have settled before the gate proceeds.</summary>
    internal readonly FieldInfo AdaptiveTask = RequireField(typeof(PerfectCullingCrossSceneSampler), "_adaptiveGridUpdateTask", typeof(Task));
    /// <summary>A Perfect Culling camera's last scheduled job handle, completed during native drain.</summary>
    internal readonly FieldInfo CameraJob = RequireField(typeof(PerfectCullingCamera), "lastJobHandle", typeof(JobHandle?));
    /// <summary>The sampler's last worker job handle, completed during native drain.</summary>
    internal readonly FieldInfo WorkerJob = RequireField(typeof(PerfectCullingCrossSceneSampler), "_lastWorkerJob", typeof(JobHandle?));
    /// <summary>The sampler's recompute-visibility job handle, completed during native drain.</summary>
    internal readonly FieldInfo RecomputeJob = RequireField(RecomputeVisibilityJobField, typeof(PerfectCullingCrossSceneSampler), "_recomputeVisibilityJobHandle", typeof(JobHandle));
    /// <summary>The sampler's static content-switcher field; static, read with a null instance.</summary>
    internal readonly FieldInfo Content = RequireField(typeof(PerfectCullingCrossSceneSampler), "_cullingGridContentSwitcher", typeof(CullingGridContentSwitcher), true);
    /// <summary>The content switcher's dynamic-visibility job handle, completed during native drain.</summary>
    internal readonly FieldInfo DynamicJob = RequireField(typeof(CullingGridContentSwitcher), "_dynamicVisibilityUpdateJobHandle", typeof(JobHandle));
    /// <summary>The content switcher's static-visibility job handle, completed during native drain.</summary>
    internal readonly FieldInfo StaticJob = RequireField(typeof(CullingGridContentSwitcher), "_staticVisibilityJobUpdateHandle", typeof(JobHandle));
    /// <summary>A screen-distance switcher's runtime renderer array, read to discover shadow proxies.</summary>
    internal readonly FieldInfo SwitcherRenderers = RequireField(typeof(ScreenDistanceSwitcher), "_runtimeRenderers", typeof(Renderer[]));
    /// <summary>A screen-distance switcher's runtime LOD delegates, read to find the cross-scene content it drives.</summary>
    internal readonly FieldInfo SwitcherDelegates = RequireField(typeof(ScreenDistanceSwitcher), "_runtimeDelegates", typeof(IBakedLODDelegate[]));
    /// <summary>A cross-scene group's counter that the decode observer compares to prove the group's visibility data was decoded.</summary>
    internal readonly FieldInfo GroupCounter = RequireField(typeof(PerfectCullingCrossSceneGroup), "int_0", typeof(int));
    /// <summary>A cross-scene group's visibility-queue lock, held while its counter and bake-group visibility are read.</summary>
    internal readonly FieldInfo VisibilityLock = RequireField(typeof(PerfectCullingCrossSceneGroup), "lockUpdateVisibilityQueues", typeof(object));
    private Func<PerfectCullingCrossSceneGroup, int> _groupCounterAccessor;
    /// <summary>
    /// Typed reader of <see cref="GroupCounter"/>, compiled lazily once per layout. <c>FieldInfo.GetValue</c> would box an Int32 per read, and
    /// the accessor is also called from Perfect Culling's native decode workers, so it must not allocate or touch Unity APIs.
    /// </summary>
    internal Func<PerfectCullingCrossSceneGroup, int> GroupCounterAccessor => _groupCounterAccessor ??= PcGeometryGate.CompileGroupCounter(GroupCounter);

    /// <summary>Resolves and validates every field.</summary>
    /// <exception cref="NotSupportedException">A field is missing or has a different type or static-ness, or Perfect Culling declares a job, thread or task field this gate does not know.</exception>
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
