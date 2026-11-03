using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using HarmonyLib;

namespace FuckThisCulling.Native;

/// <summary>
/// All-static, process-global Harmony interception of EFT's native distance and frustum light and object <c>CullingManager.Update</c>,
/// independent of Hi-Z ownership in both A and D mode.
/// </summary>
/// <remarks>
/// <para>
/// With measurement, logging and the state mirror all off, the native Update is untouched (the prefix returns true). Otherwise the prefix runs the replacement
/// <see cref="Step"/>, which times the stages of one Update and, with the state mirror, skips <c>SetVisibility</c> for objects whose observed state is unchanged
/// while preserving the native light update cadence.
/// </para>
/// <para>
/// An unsupported <c>CullingManager</c> layout leaves the native Update in place. Any fault in the replacement relinquishes mirror ownership, reports once and returns to the native Update
/// until a real setting change (<see cref="Configure"/> clears the fault). Main-thread only; the state is process-global because the Harmony hooks are static.
/// </para>
/// </remarks>
internal static class NativeCullingManager
{
    /// <summary>Harmony owner id of this interception, derived from the plugin GUID; <see cref="Uninstall"/> only unpatches this owner.</summary>
    internal const string HarmonyId = PluginInfo.Guid + ".native-culling-manager";
    private static long _setVisibilityCalls;
    private static long _customUpdateCalls;
    private static long _lightCustomUpdateCalls;
    private static long _mirrorMismatches;
    private static long _mirrorMismatchesTotal;
    private static string _unsupported;
    /// <summary>SetVisibility calls the replacement ran in the current measurement window.</summary>
    internal static long SetVisibilityCalls => _setVisibilityCalls;
    /// <summary>Native CustomUpdate calls the replacement ran in the current measurement window.</summary>
    internal static long CustomUpdateCalls => _customUpdateCalls;
    /// <summary>Light CustomUpdate calls the replacement ran in the current measurement window.</summary>
    internal static long LightCustomUpdateCalls => _lightCustomUpdateCalls;
    /// <summary>State-mirror mismatches repaired in the current measurement window.</summary>
    internal static long MirrorMismatches => _mirrorMismatches;
    /// <summary>State-mirror mismatches repaired since install; windows never reset it.</summary>
    internal static long MirrorMismatchesTotal => _mirrorMismatchesTotal;
    /// <summary>Why the CullingManager layout is unsupported, or null while it is supported.</summary>
    internal static string Unsupported => _unsupported;
    /// <summary>True while the state mirror holds mirrored slot state for a <c>CullingManager</c>.</summary>
    internal static bool MirrorActive => !ReferenceEquals(_mirroredManager, null);
    /// <summary>
    /// The status line shown in the Native CullingManager settings drawer: the last closed one-second measurement window, or the off/measuring/waiting state,
    /// followed by the mirror state and any unsupported or fault reasons.
    /// </summary>
    internal static string Status { get; private set; } = "CullingManager measurement off";
    private static bool _measureUpdateTimings;
    private static bool _logUpdateTimings;
    private static bool _stateMirrorLoop;
    private static bool _validateStateMirrorEveryFrame;
    private static bool _faulted;
    private static bool _resolutionAttempted;
    private static bool _mirrorResolutionAttempted;
    private static bool _stepMeasuring;
    private static string _faultReason;
    private static string _mirrorUnsupported;
    private static Harmony _harmony;
    private static MethodInfo _updateMethod;
    private static AccessTools.FieldRef<CullingManager, List<int>> _activeIndices;
    private static AccessTools.FieldRef<CullingManager, CullingManager.CullingObjectData[]> _objectsData;
    private static AccessTools.FieldRef<CullingLightObject, int> _lightIndex;
    private static AccessTools.FieldRef<CullingLightObject, int> _lightCurrent;
    private static AccessTools.FieldRef<CullingAdvancedLightObject, int> _advancedIndex;
    private static AccessTools.FieldRef<CullingAdvancedLightObject, int> _advancedCurrent;
    private static CullingManager _mirroredManager;
    private static ICullable[] _owner;
    private static byte[] _kind;
    private static bool[] _visible;
    private static bool[] _autocull;
    private static int[] _counter;
    private static int[] _phase;
    private static int _validationCursor;
    private static int _mismatchLogLines;
    private static long _mismatchLogStart;
    private const byte Other = 0;
    private const byte Plain = 1;
    private const byte Light = 2;
    private const byte AdvancedLight = 3;

    /// <summary>The stage of one intercepted Update; a fault reports it and the early stages still schedule the culling jobs.</summary>
    private enum Stage
    {
        /// <summary>Waiting for the native culling job to finish.</summary>
        Finish,
        /// <summary>Applying visibility and custom updates to the active slots.</summary>
        Apply,
        /// <summary>Scheduling the next culling jobs.</summary>
        Schedule,
        /// <summary>The Update finished.</summary>
        Complete,
    }

    private static Stage _stage;
    private static long _windowStart;
    private static long _frames;
    private static long _finishTicks;
    private static long _applyTicks;
    private static long _scheduleTicks;
    private static long _totalTicks;
    private static long _maxTotalTicks;
    private static long _lightsSeen;
    private static int _lastActiveCount;

    #region Install and settings

    /// <summary>
    /// Applies the measurement, logging and state-mirror settings live. A real change restarts the measurement window and clears a previous fault;
    /// disabling the mirror relinquishes its state.
    /// </summary>
    /// <param name="measure">Time each Update stage over one-second windows.</param>
    /// <param name="log">Also log each closed window (implies measuring).</param>
    /// <param name="mirror">Skip untouched objects through the state mirror.</param>
    /// <param name="validateAll">Validate every mirrored slot each frame instead of 32 round-robin.</param>
    internal static void Configure(bool measure, bool log, bool mirror, bool validateAll)
    {
        if (_measureUpdateTimings == measure && _logUpdateTimings == log && _stateMirrorLoop == mirror && _validateStateMirrorEveryFrame == validateAll)
            return;
        bool wasMeasuring = _measureUpdateTimings || _logUpdateTimings;
        if (_stateMirrorLoop && !mirror)
            Relinquish("mirror disabled");
        _measureUpdateTimings = measure;
        _logUpdateTimings = log;
        _stateMirrorLoop = mirror;
        _validateStateMirrorEveryFrame = validateAll;
        bool restart = _faulted;
        _faulted = false;
        _faultReason = null;
        if (restart || wasMeasuring != (measure || log))
        {
            ResetWindow(0);
            _stepMeasuring = false;
        }

        RefreshStatus();
    }

    /// <summary>
    /// Resolves the <c>CullingManager</c> layout and patches <c>Update</c>, then tries the mirror hooks; a mirror failure removes the partial mirror hooks and keeps the
    /// measurement-only interception. Idempotent while installed.
    /// </summary>
    /// <exception cref="NotSupportedException">The layout is unsupported; the interception is marked unsupported and uninstalled and the native Update stays untouched.</exception>
    internal static void Install()
    {
        if (_harmony != null)
            return;
        try
        {
            Resolve();
            _harmony = new Harmony(HarmonyId);
            _harmony.Patch(_updateMethod, prefix: new HarmonyMethod(typeof(NativeCullingManager), nameof(Prefix)));
            try
            {
                ResolveMirror();
                if (_mirrorUnsupported == null)
                    InstallMirrorHooks();
            }
            catch (Exception hookError)
            {
                Relinquish("mirror hook installation failed");
                _mirrorUnsupported = hookError.Message;
                // Remove partial mirror hooks without losing the measurement-only interception.
                _harmony.UnpatchSelf();
                _harmony.Patch(_updateMethod, prefix: new HarmonyMethod(typeof(NativeCullingManager), nameof(Prefix)));
            }
            RefreshStatus();
        }
        catch (Exception errorOnInstall)
        {
            SetUnsupported(errorOnInstall.Message);
            Uninstall();
            throw;
        }
    }

    /// <summary>Relinquishes the mirror and unpatches this owner's Harmony patches only; the native Update runs untouched afterwards.</summary>
    internal static void Uninstall()
    {
        Relinquish("uninstall");
        try
        {
            _harmony?.UnpatchSelf();
        }
        finally
        {
            _harmony = null;
            ResetWindow(0);
            _stepMeasuring = false;
        }
    }

    /// <summary>Marks the layout unsupported (relinquishing the mirror) so the native Update runs untouched.</summary>
    /// <param name="reason">Shown in <see cref="Status"/>.</param>
    internal static void SetUnsupported(string reason)
    {
        Relinquish("unsupported layout");
        _unsupported = reason;
        RefreshStatus();
    }

    #endregion

    #region Layout resolution

    private static void Resolve()
    {
        if (_resolutionAttempted)
        {
            if (Unsupported != null)
                throw new NotSupportedException(Unsupported);
            return;
        }
        _resolutionAttempted = true;
        try
        {
            _updateMethod = ExactMethod(typeof(CullingManager), "Update", typeof(void), Type.EmptyTypes);
            _activeIndices = AccessTools.FieldRefAccess<CullingManager, List<int>>("_activeSpheresIndices");
            _objectsData = AccessTools.FieldRefAccess<CullingManager, CullingManager.CullingObjectData[]>("_objectsData");
            if (_activeIndices == null || _objectsData == null)
                throw new NotSupportedException("Unsupported CullingManager private fields");
        }
        catch (Exception error)
        {
            SetUnsupported("CullingManager layout: " + error.Message);
            throw new NotSupportedException(Unsupported, error);
        }
    }

    private static void ResolveMirror()
    {
        if (_mirrorResolutionAttempted)
            return;
        _mirrorResolutionAttempted = true;
        try
        {
            _lightIndex = AccessTools.FieldRefAccess<CullingLightObject, int>("_updateIndex");
            _lightCurrent = AccessTools.FieldRefAccess<CullingLightObject, int>("_currentUpdateIndex");
            _advancedIndex = AccessTools.FieldRefAccess<CullingAdvancedLightObject, int>("_updateIndex");
            _advancedCurrent = AccessTools.FieldRefAccess<CullingAdvancedLightObject, int>("_currentUpdateIndex");
            if (_lightIndex == null || _lightCurrent == null || _advancedIndex == null || _advancedCurrent == null)
                throw new NotSupportedException("missing light counter fields");
        }
        catch (Exception error)
        {
            _mirrorUnsupported = error.Message;
        }
    }

    private static MethodInfo ExactMethod(Type type, string name, Type result, Type[] arguments)
    {
        var method = type.GetMethod(
            name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
            null,
            arguments,
            null);
        if (method == null || method.IsStatic || method.ReturnType != result || method.ContainsGenericParameters)
            throw new NotSupportedException("Unsupported " + type.Name + "." + name + " signature");
        return method;
    }

    private static void InstallMirrorHooks()
    {
        // Resolve the entire contract before installing any observer.
        var setVisibility = ExactMethod(typeof(CullingObject), "SetVisibility", typeof(void), [typeof(bool)]);
        var setAutocull = ExactMethod(typeof(CullingObject), "SetAutocullVisibility", typeof(void), [typeof(bool)]);
        var register = ExactMethod(typeof(CullingManager), "Register", typeof(int), [typeof(ICullable)]);
        var settings = ExactMethod(typeof(CullingManager), "UpdateCullingSettings", typeof(void), [typeof(ICullable), typeof(int)]);
        var unregister = ExactMethod(typeof(CullingManager), "Unregister", typeof(void), [typeof(ICullable)]);
        var clear = ExactMethod(typeof(CullingManager), "ClearAllData", typeof(void), Type.EmptyTypes);
        _harmony.Patch(setVisibility, postfix: new HarmonyMethod(typeof(NativeCullingManager), nameof(ObjectStatePostfix)));
        _harmony.Patch(setAutocull, postfix: new HarmonyMethod(typeof(NativeCullingManager), nameof(ObjectStatePostfix)));
        _harmony.Patch(register, postfix: new HarmonyMethod(typeof(NativeCullingManager), nameof(RegisterPostfix)));
        _harmony.Patch(settings, postfix: new HarmonyMethod(typeof(NativeCullingManager), nameof(SettingsPostfix)));
        _harmony.Patch(unregister, prefix: new HarmonyMethod(typeof(NativeCullingManager), nameof(UnregisterPrefix)));
        _harmony.Patch(clear, prefix: new HarmonyMethod(typeof(NativeCullingManager), nameof(ClearPrefix)));
    }

    #endregion

    #region Update interception

    private static bool Prefix(CullingManager __instance)
    {
        if (!(_measureUpdateTimings || _logUpdateTimings || _stateMirrorLoop) || _faulted || _unsupported != null)
            return true;
        _stage = Stage.Finish;
        try
        {
            Step(__instance, _stateMirrorLoop, _validateStateMirrorEveryFrame, _measureUpdateTimings || _logUpdateTimings);
        }
        catch (Exception error)
        {
            Fault(_stage + ": " + error.Message, error);
            if (_stage is Stage.Finish or Stage.Apply)
            {
                try
                {
                    __instance.ScheduleCullingJobs();
                }
                catch (Exception)
                {
                    /* The interception fault has already been reported once. */
                }
            }
        }
        return false;
    }

    /// <summary>
    /// One replacement Update: finish the culling job, apply visibility and custom updates to the active slots, then schedule the next jobs.
    /// Native field/list re-reads across callbacks are deliberate: setters can change membership. A failure faults the interception and rethrows.
    /// </summary>
    /// <param name="manager">The manager being updated.</param>
    /// <param name="mirror">Use the state mirror.</param>
    /// <param name="validateAll">Validate every mirrored slot instead of 32 round-robin.</param>
    /// <param name="measure">Record stage timings and call counters.</param>
    internal static void Step(CullingManager manager, bool mirror, bool validateAll, bool measure)
    {
        try
        {
            StepCore(manager, mirror, validateAll, measure);
        }
        catch (Exception error)
        {
            Fault(_stage + ": " + error.Message, error);
            throw;
        }
    }

    private static void StepCore(CullingManager manager, bool mirror, bool validateAll, bool measure)
    {
        _stage = Stage.Finish;
        Resolve();
        if (mirror)
            ResolveMirror();
        mirror = mirror && !_faulted && _mirrorUnsupported == null;
        if (!mirror)
            Relinquish("native Update");
        else if (!ReferenceEquals(_mirroredManager, manager))
            Relinquish("manager changed");
        long start = measure ? Stopwatch.GetTimestamp() : 0;
        if (measure && !_stepMeasuring)
        {
            ResetWindow(start);
            _stepMeasuring = true;
        }
        else if (!measure && _stepMeasuring)
        {
            ResetWindow(0);
            _stepMeasuring = false;
            RefreshStatus();
        }
        manager.FinishCullingJob();
        long finished = measure ? Stopwatch.GetTimestamp() : 0;
        _stage = Stage.Apply;
        // Both fields are readonly; retain their containers, but re-read entries after callbacks.
        var active = _activeIndices(manager);
        var data = _objectsData(manager);
        if (mirror)
        {
            EnsureMirror(manager, data);
            ValidateMirror(data, validateAll, measure);
        }
        int count = active.Count;
        bool hasManager = mirror && (bool)CullingManager.Instance;
        long lights = 0;
        for (int i = 0; i < count; i++)
        {
            int slot = active[i];
            if (mirror && ReferenceEquals(_mirroredManager, manager))
                ApplyMirror(manager, data, slot, hasManager, measure, ref lights);
            else
                ApplyNative(data, slot, measure, ref lights);
        }
        long applied = measure ? Stopwatch.GetTimestamp() : 0;
        _stage = Stage.Schedule;
        manager.ScheduleCullingJobs();
        _stage = Stage.Complete;
        if (!measure)
            return;
        long scheduled = Stopwatch.GetTimestamp();
        long total = scheduled - start;
        _frames++;
        _finishTicks += finished - start;
        _applyTicks += applied - finished;
        _scheduleTicks += scheduled - applied;
        _totalTicks += total;
        if (total > _maxTotalTicks)
            _maxTotalTicks = total;
        _lastActiveCount = count;
        _lightsSeen += lights;
        if (scheduled - _windowStart >= Stopwatch.Frequency)
            CloseWindow(scheduled);
    }

    private static byte Classify(ICullable obj)
    {
        if (ReferenceEquals(obj, null))
            return Other;
        var type = obj.GetType();
        if (type == typeof(CullingLightObject) || type == typeof(CullingLightObjectInverse))
            return Light;
        if (type == typeof(CullingAdvancedLightObject))
            return AdvancedLight;
        if (type == typeof(CullingObject) || type == typeof(FollowerCullingObject))
            return Plain;
        return Other;
    }

    private static void ApplyNative(CullingManager.CullingObjectData[] data, int slot, bool measure, ref long lights)
    {
        ref var entry = ref data[slot];
        var obj = entry.CullingObject;
        if (measure && IsLight(Classify(obj)))
            lights++;
        obj.SetVisibility(entry.JobVisibilityFlag);
        if (measure)
            _setVisibilityCalls++;
        entry.VisibilityData.InOpticFructum = false;
        NativeCustomUpdate(data, slot, measure);
    }

    private static bool IsLight(byte value)
    {
        return value is Light or AdvancedLight;
    }

    private static void NativeCustomUpdate(CullingManager.CullingObjectData[] data, int slot, bool measure)
    {
        ref var entry = ref data[slot];
        if (!entry.CullingObject.IsAutocullVisible)
            return;
        var obj = entry.CullingObject;
        bool isLight = measure && IsLight(Classify(obj));
        obj.CustomUpdate();
        if (measure)
        {
            _customUpdateCalls++;
            if (isLight)
                _lightCustomUpdateCalls++;
        }
    }

    #endregion

    #region State mirror

    private static void EnsureMirror(CullingManager manager, CullingManager.CullingObjectData[] data)
    {
        int length = data.Length;
        if (ReferenceEquals(_mirroredManager, manager) && _owner.Length == length)
            return;
        Relinquish("storage changed");
        _owner = new ICullable[length];
        _kind = new byte[length];
        _visible = new bool[length];
        _autocull = new bool[length];
        _counter = new int[length];
        _phase = new int[length];
        _mirroredManager = manager;
        _validationCursor = 0;
        for (int slot = 0; slot < length; slot++)
            SyncSlot(data, slot);
    }

    private static void SyncSlot(CullingManager.CullingObjectData[] data, int slot)
    {
        var obj = data[slot].CullingObject;
        bool same = ReferenceEquals(_owner[slot], obj);
        if (!same)
            FlushSlot(slot);
        byte type = Classify(obj);
        _owner[slot] = obj;
        _kind[slot] = type;
        if (type == Other)
        {
            _visible[slot] = _autocull[slot] = false;
            _counter[slot] = _phase[slot] = 0;
            return;
        }
        var culling = (CullingObject)obj;
        _visible[slot] = culling.IsVisible;
        _autocull[slot] = culling.IsAutocullVisible;
        if (type == Light)
        {
            var light = (CullingLightObject)obj;
            if (!same)
                _counter[slot] = _lightCurrent(light);
            _phase[slot] = _lightIndex(light);
        }
        else if (type == AdvancedLight)
        {
            var light = (CullingAdvancedLightObject)obj;
            if (!same)
                _counter[slot] = _advancedCurrent(light);
            _phase[slot] = _advancedIndex(light);
        }
    }

    private static void ApplyMirror(
        CullingManager manager,
        CullingManager.CullingObjectData[] data,
        int slot,
        bool hasManager,
        bool measure,
        ref long lights)
    {
        ref var entry = ref data[slot];
        if (!ReferenceEquals(_owner[slot], entry.CullingObject))
            SyncSlot(data, slot);
        byte type = _kind[slot];
        if (measure && IsLight(type))
            lights++;
        bool flag = entry.JobVisibilityFlag;
        if (type == Other || flag != _visible[slot])
        {
            entry.CullingObject.SetVisibility(flag);
            if (measure)
                _setVisibilityCalls++;
            if (!ReferenceEquals(_mirroredManager, manager))
            {
                entry.VisibilityData.InOpticFructum = false;
                NativeCustomUpdate(data, slot, measure);
                return;
            }
            // Also supports direct Step without installed observers.
            if (!ReferenceEquals(_owner[slot], entry.CullingObject))
            {
                SyncSlot(data, slot);
            }
            else if (_kind[slot] != Other)
            {
                var culling = (CullingObject)_owner[slot];
                _visible[slot] = culling.IsVisible;
                _autocull[slot] = culling.IsAutocullVisible;
            }
        }
        entry.VisibilityData.InOpticFructum = false;
        type = _kind[slot];
        if (type == Other)
        {
            NativeCustomUpdate(data, slot, measure);
            return;
        }
        if (!_autocull[slot])
            return;
        if (type == Plain)
        {
            _owner[slot].CustomUpdate();
            if (measure)
                _customUpdateCalls++;
            return;
        }
        if (type == Light && !hasManager)
            return;
        int previous = _counter[slot];
        int next = (previous + 1) % 20;
        _counter[slot] = next;
        if (next != _phase[slot])
            return;
        var obj = _owner[slot];
        if (type == Light)
            _lightCurrent((CullingLightObject)obj) = previous;
        else
            _advancedCurrent((CullingAdvancedLightObject)obj) = previous;
        obj.CustomUpdate();
        if (measure)
        {
            _customUpdateCalls++;
            _lightCustomUpdateCalls++;
        }
        int actual = type == Light ? _lightCurrent((CullingLightObject)obj) : _advancedCurrent((CullingAdvancedLightObject)obj);
        if (actual != next)
            throw new InvalidOperationException("State mirror light counter diverged at slot " + slot);
    }

    private static void ValidateMirror(CullingManager.CullingObjectData[] data, bool all, bool measure)
    {
        int length = _owner.Length;
        int remaining = all ? length : Math.Min(32, length);
        for (int i = 0; i < remaining; i++)
        {
            int slot = _validationCursor;
            _validationCursor = (_validationCursor + 1) % length;
            if (!ReferenceEquals(_owner[slot], data[slot].CullingObject))
            {
                SyncSlot(data, slot);
                continue;
            }
            if (_kind[slot] == Other)
                continue;
            var obj = (CullingObject)_owner[slot];
            if (_visible[slot] == obj.IsVisible && _autocull[slot] == obj.IsAutocullVisible)
                continue;
            _mirrorMismatchesTotal++;
            if (measure)
                _mirrorMismatches++;
            SyncSlot(data, slot);
            long now = Stopwatch.GetTimestamp();
            if (!measure && (_mismatchLogStart == 0 || now - _mismatchLogStart >= Stopwatch.Frequency))
            {
                _mismatchLogStart = now;
                _mismatchLogLines = 0;
            }
            if (_mismatchLogLines < 5)
            {
                _mismatchLogLines++;
                Log.Debug("CullingManager state mirror mismatch: " + obj.name + " slot=" + slot);
            }
        }
    }

    private static void FlushSlot(int slot)
    {
        if (!IsLight(_kind[slot]))
            return;
        var obj = _owner[slot];
        if (ReferenceEquals(obj, null) || !((UnityEngine.Object)obj))
            return;
        if (_kind[slot] == Light)
            _lightCurrent((CullingLightObject)obj) = _counter[slot];
        else
            _advancedCurrent((CullingAdvancedLightObject)obj) = _counter[slot];
    }

    /// <summary>
    /// Writes each mirrored light's tracked counter back to its native object, then drops the mirror arrays so the native Update owns the cadence again.
    /// A no-op while the mirror is inactive; a failing write faults the interception after every slot was attempted.
    /// </summary>
    /// <param name="reason">Why ownership is returned.</param>
    internal static void Relinquish(string reason)
    {
        if (!MirrorActive)
            return;
        Exception failure = null;
        for (int slot = 0; slot < _owner.Length; slot++)
        {
            try
            {
                FlushSlot(slot);
            }
            catch (Exception error)
            {
                failure ??= error;
            }
        }
        _mirroredManager = null;
        _owner = null;
        _kind = null;
        _visible = null;
        _autocull = null;
        _counter = null;
        _phase = null;
        _validationCursor = 0;
        if (failure != null)
            Fault("relinquishing mirror (" + reason + ")", failure);
    }

    private static void ObjectStatePostfix(CullingObject __instance)
    {
        if (!MirrorActive)
            return;
        try
        {
            int slot = __instance.Index;
            if ((uint)slot >= (uint)_owner.Length || !ReferenceEquals(_owner[slot], __instance))
                return;
            _visible[slot] = __instance.IsVisible;
            _autocull[slot] = __instance.IsAutocullVisible;
        }
        catch (Exception error)
        {
            Fault("object state observer", error);
        }
    }

    private static void RegisterPostfix(CullingManager __instance, int __result)
    {
        if (!ReferenceEquals(_mirroredManager, __instance))
            return;
        try
        {
            if (__result >= 0)
                SyncSlot(_objectsData(__instance), __result);
        }
        catch (Exception error)
        {
            Fault("registration observer", error);
        }
    }

    private static void SettingsPostfix(CullingManager __instance, int __1)
    {
        if (!ReferenceEquals(_mirroredManager, __instance))
            return;
        try
        {
            SyncSlot(_objectsData(__instance), __1);
        }
        catch (Exception error)
        {
            Fault("settings observer", error);
        }
    }

    private static void UnregisterPrefix(CullingManager __instance, ICullable __0)
    {
        if (!ReferenceEquals(_mirroredManager, __instance))
            return;
        try
        {
            int slot = __0.Index;
            if ((uint)slot >= (uint)_owner.Length || !ReferenceEquals(_owner[slot], __0))
                return;
            FlushSlot(slot);
            _owner[slot] = null;
            _kind[slot] = Other;
            _visible[slot] = _autocull[slot] = false;
            _counter[slot] = _phase[slot] = 0;
        }
        catch (Exception error)
        {
            Fault("unregistration observer", error);
        }
    }

    private static void ClearPrefix(CullingManager __instance)
    {
        if (!ReferenceEquals(_mirroredManager, __instance))
            return;
        try
        {
            Relinquish("manager cleared");
        }
        catch (Exception error)
        {
            Fault("clear observer", error);
        }
    }

    #endregion

    #region Fault and status

    private static void Fault(string reason, Exception error)
    {
        bool first = !_faulted;
        _faulted = true;
        if (first)
            _faultReason = reason;
        Relinquish("fault");
        if (!first)
            return;
        ResetWindow(0);
        _stepMeasuring = false;
        RefreshStatus();
        Log.Error("CullingManager interception faulted; using native Update until a toggle changes: " + error);
    }

    private static void ResetWindow(long start)
    {
        _windowStart = start;
        _frames = _finishTicks = _applyTicks = _scheduleTicks = _totalTicks = _maxTotalTicks = _lightsSeen = 0;
        _lastActiveCount = 0;
        _setVisibilityCalls = _customUpdateCalls = _lightCustomUpdateCalls = _mirrorMismatches = 0;
        _mismatchLogLines = 0;
        _mismatchLogStart = start;
    }

    private static void CloseWindow(long now)
    {
        double ms = 1000.0 / Stopwatch.Frequency;
        double perFrame = ms / _frames;
        Status = string.Format(
            CultureInfo.InvariantCulture,
            "CullingManager {0:F2}s {1}f n={2} lights={3:F0} ms/frame total={4:F3} (max {5:F3}) finish={6:F3} apply={7:F3} schedule={8:F3} | setVis {9} | customUpdate {10} (lights {11}) | mirror {12} mismatches {13}",
            (double)(now - _windowStart) / Stopwatch.Frequency,
            _frames,
            _lastActiveCount,
            (double)_lightsSeen / _frames,
            _totalTicks * perFrame,
            _maxTotalTicks * ms,
            _finishTicks * perFrame,
            _applyTicks * perFrame,
            _scheduleTicks * perFrame,
            SetVisibilityCalls,
            CustomUpdateCalls,
            LightCustomUpdateCalls,
            MirrorActive ? "on" : "off",
            MirrorMismatches) + Reasons();
        ResetWindow(now);
        if (_logUpdateTimings)
            Log.Debug(Status);
    }

    private static string Reasons()
    {
        return (Unsupported == null ? "" : " | unsupported: " + Unsupported)
            + (_mirrorUnsupported == null ? "" : " | state mirror unsupported: " + _mirrorUnsupported)
            + (_faulted ? " | faulted: " + _faultReason : "");
    }

    private static void RefreshStatus()
    {
        Status = (Unsupported != null || _faulted || !(_measureUpdateTimings || _logUpdateTimings)
                ? "CullingManager measurement off"
                : "CullingManager measuring; waiting for a 1 s Update window")
            + " | mirror " + (MirrorActive ? "on" : "off") + Reasons();
    }

    #endregion
}
