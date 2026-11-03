using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling.PerfectCulling;

/// <summary>
/// Observes completed native packed-cell decode and zlib completion without replacing the decoder, and publishes which cross-scene groups a
/// complete decode covered, so desired-visibility readers can prove the bake-group data they read is current.
/// </summary>
/// <remarks>
/// Static and shared by every gate; each observing gate owns one Harmony handle. The hooks run on Perfect Culling's native decode workers: they
/// use thread-static read state, publish under one lock, never touch Unity APIs and never throw into the decoder. An observer failure invalidates
/// only the readiness proof (fail open): native PC data continues and readers wait or fall back to applied flags.
/// </remarks>
internal static class PcDecodeObserver
{
    // One Harmony handle per observing gate, as when each gate held its own handle; all share ObserverId.
    private static readonly Dictionary<object, Harmony> ObserverHarmonies = [];
    private const BindingFlags Methods = BindingFlags.Public | BindingFlags.NonPublic |
                                         BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
    private const string ObserverId = PluginInfo.Guid + ".pc-static-writers.decode";
    private static readonly object DecodeLock = new();
    private static readonly Dictionary<PerfectCullingCrossSceneGroup, int> DecodedGroups = [];
    private static readonly FieldInfo GroupCounter = typeof(PerfectCullingCrossSceneGroup).GetField("int_0", Methods);
    private static readonly FieldInfo VisibilityLock = typeof(PerfectCullingCrossSceneGroup).GetField("lockUpdateVisibilityQueues", Methods);
    // Typed counter read for DecodeCallbackPostfix, which runs on PC's native decode workers: no boxing, no Unity API. Compiled in Observe.
    private static volatile Func<PerfectCullingCrossSceneGroup, int> _groupCounterOf;
    private static readonly Type RecomputeType = typeof(PerfectCullingCrossSceneSampler.RecomputeVisibilityJob);
    private static readonly FieldInfo ActiveCell = typeof(PerfectCullingCrossSceneSampler).GetField("_activeCell", Methods);
    private static int _observerEpoch;
    private static int _decodedEpoch;
    private static int _decodedCell = -1;
    private static long _decodeGeneration;
    private static Vector3 _decodedPosition;
    private static string _observerError;
    private static int _observerFailureLogged;
    [ThreadStatic] private static bool _readingDecode;
    [ThreadStatic] private static bool _decodeValid;
    [ThreadStatic] private static bool _inflateCompleted;
    [ThreadStatic] private static int _readingEpoch;
    [ThreadStatic] private static int _readingCell;
    [ThreadStatic] private static Vector3 _readingPosition;
    [ThreadStatic] private static Dictionary<PerfectCullingCrossSceneGroup, int> _readingGroups;

    #region Observer lifecycle

    /// <summary>
    /// Installs the decode observation for an owner: a prefix, postfix and finalizer on PC's <c>DecompressCullingCell</c>, a postfix on the recompute job's
    /// <c>DecompressCallback</c> and a postfix on the zlib <c>inflate</c>. Every target is resolved before anything is patched; a failed patch stops observing.
    /// A no-op when the owner already observes.
    /// </summary>
    /// <param name="owner">The observing gate; never null.</param>
    /// <exception cref="NotSupportedException">The group counters, decoder or zlib method have an unsupported layout.</exception>
    internal static void Observe(object owner)
    {
        if (owner == null)
            throw new ArgumentNullException(nameof(owner));
        if (ObserverHarmonies.ContainsKey(owner))
            return;
        if (GroupCounter == null || GroupCounter.FieldType != typeof(int) || ActiveCell == null || VisibilityLock == null)
            throw new NotSupportedException("Unsupported PC desired visibility counters/observer");
        _groupCounterOf = PcGeometryGate.CompileGroupCounter(GroupCounter);
        var callback = PcWriterSuppression.Require(RecomputeType, "DecompressCallback", false, typeof(TemporaryCullingCellData));
        var decompressor = typeof(PerfectCullingCrossSceneSampler).Assembly.GetType("Koenigz.PerfectCulling.EFT.PackedCullingGridData+IndexDataDecompressor", true);
        MethodInfo decode = null;
        foreach (var method in decompressor.GetMethods(Methods))
        {
            var args = method.GetParameters();
            if (method.Name == "DecompressCullingCell" && args.Length == 2 && args[0].ParameterType == typeof(int) && typeof(Delegate).IsAssignableFrom(args[1].ParameterType))
                decode = method;
        }
        if (decode == null)
            throw new NotSupportedException("Unsupported PC cell decoder");
        var inflater = decompressor.GetField("_zStream", Methods)?.FieldType.GetMethod("inflate", Methods, null, [typeof(int)], null);
        if (inflater == null || inflater.ReturnType != typeof(int))
            throw new NotSupportedException("Unsupported PC zlib decoder");
        var observerHarmony = new Harmony(ObserverId);
        ObserverHarmonies[owner] = observerHarmony;
        try
        {
            observerHarmony.Patch(decode, prefix: new HarmonyMethod(typeof(PcDecodeObserver), nameof(DecodePrefix)),
                postfix: new HarmonyMethod(typeof(PcDecodeObserver), nameof(DecodePostfix)),
                finalizer: new HarmonyMethod(typeof(PcDecodeObserver), nameof(DecodeFinalizer)));
            observerHarmony.Patch(callback, postfix: new HarmonyMethod(typeof(PcDecodeObserver), nameof(DecodeCallbackPostfix)));
            observerHarmony.Patch(inflater, postfix: new HarmonyMethod(typeof(PcDecodeObserver), nameof(InflatePostfix)));
        }
        catch
        {
            StopObserving(owner);
            throw;
        }
    }

    /// <summary>
    /// Removes the owner's decode patches after completing every sampler's pending recompute job, so in-flight callbacks settle before their detours go
    /// (preparation can be cancelled before geometry ownership starts). Always forgets the owner and starts a new observation epoch. A no-op when the owner does not observe.
    /// </summary>
    /// <param name="owner">The observing gate.</param>
    internal static void StopObserving(object owner)
    {
        if (owner == null || !ObserverHarmonies.TryGetValue(owner, out var observerHarmony))
            return;
        try
        {
            // Preparation can be cancelled before geometry ownership starts. Settle callbacks
            // there too before removing their detours; no new native jobs are submitted here.
            var job = PcLayout.RecomputeVisibilityJobField;
            foreach (var sampler in Resources.FindObjectsOfTypeAll<PerfectCullingCrossSceneSampler>())
            {
                if (PcGeometryGate.SceneObject(sampler) && job.GetValue(sampler) is Unity.Jobs.JobHandle handle)
                    handle.Complete();
            }
        }
        finally
        {
            try
            {
                foreach (var method in new List<MethodBase>(observerHarmony.GetPatchedMethods()))
                    observerHarmony.Unpatch(method, HarmonyPatchType.All, ObserverId);
            }
            finally
            {
                ObserverHarmonies.Remove(owner);
                NewObserver();
            }
        }
    }

    /// <summary>
    /// Starts a new observation epoch: published decode data is discarded, so readiness requires a decode that starts after this call
    /// (a decode in flight under the old epoch is never published). Also clears the recorded observer error.
    /// </summary>
    internal static void NewObserver()
    {
        lock (DecodeLock)
        {
            unchecked
            {
                _observerEpoch++;
            }
            _decodedEpoch = -1;
            _decodedCell = -1;
            DecodedGroups.Clear();
            _observerError = null;
        }
    }

    #endregion

    #region Decode hooks

    private static void ObserverFailure(string stage, Exception error)
    {
        // Observer failures invalidate only our readiness proof. They must never skip, replace,
        // or throw into the original PC decoder/data callback, including on worker threads.
        _readingDecode = false;
        _decodeValid = false;
        _inflateCompleted = false;
        try
        {
            _readingGroups?.Clear();
            lock (DecodeLock)
            {
                _decodedEpoch = -1;
                DecodedGroups.Clear();
                _observerError = "decode observer failed at " + stage;
            }
        }
        catch (Exception) { }
        if (System.Threading.Interlocked.Exchange(ref _observerFailureLogged, 1) == 0)
        {
            Log.Warning("Hi-Z PC decode observer failed open at " + stage + ": " + error.GetType().Name + ": " + error.Message +
                "; native PC data continues, desired seed waits or falls back to applied flags.");
        }
    }

    /// <summary>
    /// Harmony prefix on <c>DecompressCullingCell</c>. Starts a read only when the decode serves <c>RecomputeVisibilityJob</c> (query decompression
    /// does not publish bake-group desired data); captures the cell, observer position and epoch, and invalidates the published decode.
    /// </summary>
    /// <param name="__0">The culling cell id being decoded.</param>
    /// <param name="__1">The data callback delegate of the decode.</param>
    internal static void DecodePrefix(int __0, Delegate __1)
    {
        _readingDecode = false;
        try
        {
            // Query decompression uses the same decoder, but does not publish bake-group desired data.
            _readingDecode = __1 != null && __1.Method.DeclaringType == RecomputeType;
            if (!_readingDecode)
                return;
            _readingGroups ??= [];
            _readingGroups.Clear();
            _decodeValid = true;
            _inflateCompleted = false;
            _readingCell = __0;
            _readingPosition = ((PerfectCullingCrossSceneSampler.RecomputeVisibilityJob)__1.Target).ObservePosition;
            lock (DecodeLock)
            {
                _readingEpoch = _observerEpoch;
                _decodedEpoch = -1; // An in-flight/failed replacement cannot borrow an earlier successful decode.
            }
        }
        catch (Exception error)
        {
            ObserverFailure("decode prefix", error);
        }
    }

    /// <summary>
    /// Harmony postfix on zlib <c>inflate</c>. Marks the read inflated only for <c>Z_STREAM_END</c>: the native decoder ignores zlib's return code, and
    /// a partial or error stream must never certify readiness.
    /// </summary>
    /// <param name="__result">The inflate return code.</param>
    internal static void InflatePostfix(int __result)
    {
        // Native DecompressCullingCell ignores zlib's return code. Require Z_STREAM_END,
        // not a partial/error stream whose old output buffer could still yield callbacks.
        try
        {
            if (_readingDecode)
                _inflateCompleted = __result == 1;
        }
        catch (Exception error)
        {
            ObserverFailure("inflate postfix", error);
        }
    }

    /// <summary>
    /// Harmony postfix on the recompute job's <c>DecompressCallback</c>, run on a native decode worker. Records each updated group's counter under
    /// the group's visibility lock, and marks the read invalid when any index is out of range (the native update swallows such partial updates).
    /// </summary>
    /// <param name="__0">The decoded cell data the callback received.</param>
    internal static void DecodeCallbackPostfix(TemporaryCullingCellData __0)
    {
        if (!_readingDecode)
            return;
        try
        {
            var group = PerfectCullingAdaptiveGrid.Instance.RuntimeGroupMapping[__0.CullingGroupId];
            // RuntimeUpdateVisibilitySetPackedMT swallows invalid-index exceptions. Such a partial
            // update must never certify readiness even when the outer decompressor returns normally.
            var indices = __0.Indices;
            if (indices != null)
            {
                for (int i = 0; i < indices.Count; i++)
                {
                    if (indices.Buffer[i] >= group.bakeGroups.Length || group.bakeGroups[indices.Buffer[i]] == null)
                    {
                        _decodeValid = false;
                        return;
                    }
                }
            }

            lock (VisibilityLock.GetValue(group))
                _readingGroups[group] = _groupCounterOf(group);
        }
        catch (Exception error)
        {
            ObserverFailure("data callback postfix", error);
        }
    }

    /// <summary>
    /// Harmony postfix on <c>DecompressCullingCell</c>. Publishes the read as the current decode only when it is valid, inflated to stream end, has
    /// at least one group and still belongs to the current epoch; bumps the decode generation.
    /// </summary>
    internal static void DecodePostfix()
    {
        if (!_readingDecode)
            return;
        _readingDecode = false;
        try
        {
            // Empty payloads emit no callbacks; partial/error inflates never certify readiness.
            if (!_decodeValid || !_inflateCompleted || _readingGroups.Count == 0)
                return;
            lock (DecodeLock)
            {
                if (_readingEpoch != _observerEpoch)
                    return;
                DecodedGroups.Clear();
                foreach (var pair in _readingGroups)
                    DecodedGroups.Add(pair.Key, pair.Value);
                _decodedEpoch = _readingEpoch;
                _decodedCell = _readingCell;
                _decodedPosition = _readingPosition;
                _decodeGeneration++;
                _observerError = null;
            }
        }
        catch (Exception error)
        {
            ObserverFailure("decode postfix", error);
        }
        finally
        {
            try
            {
                _readingGroups?.Clear();
            }
            catch (Exception error)
            {
                ObserverFailure("decode cleanup", error);
            }
        }
    }

    /// <summary>
    /// Harmony finalizer on <c>DecompressCullingCell</c>. A throwing decode drops the in-flight read and invalidates the published decode.
    /// </summary>
    /// <param name="__exception">The decoder's exception, if any.</param>
    /// <returns>The same exception, unchanged.</returns>
    internal static Exception DecodeFinalizer(Exception __exception)
    {
        try
        {
            if (__exception != null && _readingDecode)
            {
                _readingDecode = false;
                _readingGroups?.Clear();
                lock (DecodeLock)
                {
                    _decodedEpoch = -1;
                    DecodedGroups.Clear();
                }
            }
        }
        catch (Exception error)
        {
            ObserverFailure("decode finalizer", error);
        }
        return __exception;
    }

    #endregion

    #region Readiness

    /// <summary>
    /// Whether a decode of the current epoch is published for the current culling cell. For continuously re-evaluated followers (retained details,
    /// uncertain follows, light eligibility), which use PC's own rule: <c>RecomputeVisibilityJob</c> keeps a decoded cell's visibility while that cell
    /// stays the nearest overlapping one, even when the observer is outside its bounds, so position never gates readiness here.
    /// A nearest-cell change shows up as a changed published cell id and invalidates immediately.
    /// </summary>
    /// <param name="generation">The decode generation; changes with every published decode.</param>
    /// <param name="cell">The currently published culling cell id.</param>
    /// <param name="reason">Why the data is not ready; null when it is.</param>
    /// <returns>True when the published decode can be used.</returns>
    internal static bool DesiredReady(out long generation, out int cell, out string reason)
        => DesiredReadyCore(null, out generation, out cell, out reason);

    /// <summary>
    /// One-shot startup-seed form of <see cref="DesiredReady"/>: the published cell id may still be stale right after spawn/teleport, so a decode
    /// taken at a different observer position is only borrowed while the camera remains inside the active cell.
    /// </summary>
    /// <param name="position">The observer position now.</param>
    /// <param name="generation">The decode generation; changes with every published decode.</param>
    /// <param name="cell">The currently published culling cell id.</param>
    /// <param name="reason">Why the data is not ready; null when it is.</param>
    /// <returns>True when the published decode can be used.</returns>
    internal static bool DesiredReadyAt(Vector3 position, out long generation, out int cell, out string reason)
        => DesiredReadyCore(position, out generation, out cell, out reason);

    private static bool DesiredReadyCore(Vector3? position, out long generation, out int cell, out string reason)
    {
        try
        {
            lock (DecodeLock)
            {
                generation = _decodeGeneration;
                cell = PerfectCullingCrossSceneSampler.CullingCellId;
                if (_decodedEpoch != _observerEpoch)
                {
                    reason = _observerError ?? "no successful decode since gameplay camera activation";
                    return false;
                }

                if (cell != _decodedCell)
                {
                    reason = "observer cell changed after decode";
                    return false;
                }
                if (position.HasValue && (position.Value - _decodedPosition).sqrMagnitude > 0.01f)
                {
                    // Movement inside the already-decoded oriented cell does not require another decode.
                    bool inside = false;
                    if (ActiveCell.GetValue(null) is CullingCellData current && current.RuntimeCellId == cell)
                        current.CellBounds.ClosestPointOriented(position.Value, out inside);
                    if (!inside)
                    {
                        reason = "observer moved outside decoded cell";
                        return false;
                    }
                }
                reason = null;
                return true;
            }
        }
        catch (Exception error)
        {
            ObserverFailure("readiness", error);
            generation = 0;
            cell = -1;
            reason = "decode observer failed at readiness";
            return false;
        }
    }

    /// <summary>Whether the published decode covered the group with the same counter value, so the group's bake-group data matches the decode.</summary>
    /// <param name="group">The cross-scene group.</param>
    /// <param name="counter">The group's current counter, read under its visibility lock.</param>
    /// <returns>False when no decode of the current epoch is published or the group is absent or changed.</returns>
    internal static bool GroupDecoded(PerfectCullingCrossSceneGroup group, int counter)
    {
        try
        {
            lock (DecodeLock)
                return !ReferenceEquals(group, null) && _decodedEpoch == _observerEpoch && DecodedGroups.TryGetValue(group, out int decodedCounter) && decodedCounter == counter;
        }
        catch (Exception error)
        {
            ObserverFailure("group readiness", error);
            return false;
        }
    }

    #endregion
}
