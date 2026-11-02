using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling
{
    // Adaptive cell/query/decode data stay native; only static geometry writers stop.
    // RecomputeSwitchQueuesMT clears both queues before rebuilding at most one entry per bake group:
    // it has no renderer writes and cannot accumulate queues while UpdateSwitchQueues is intercepted.
    // Toggle also drives baked light/analytic/LOD eligibility: suppressing it preserves the existing handoff,
    // while native light distance/frustum policy and ObservedCullingObject dynamic eligibility keep running.
    internal sealed class PcDynamicGridPassthrough
    {
        private const string HarmonyId = PluginInfo.Guid + ".pc-static-writers";
        private const BindingFlags Methods = BindingFlags.Public | BindingFlags.NonPublic |
                                             BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        private static volatile bool engaged;
        private Harmony harmony;
        internal bool IsInstalled => harmony != null;
        internal const string SuppressedWriters = "PerfectCullingCamera.CamPreCullOptimized, PerfectCullingCrossSceneSampler.UpdateScreenDistanceSwitchMT, CullingGridContentSwitcher.LateUpdate/UpdateStaticObjectsSwitchQueue/UpdateStaticObjects, PerfectCullingCrossSceneGroup.UpdateSwitchQueues, PerfectCullingBakeGroup.set_IsEnabled/Toggle/RuntimeSetForceRenderingOff, PerfectCullingBakingBehaviour.ToggleAllRenderers, ScreenDistanceSwitcher.Show/EnableScreenDistanceSwitcher";

        internal static bool StaticWriterPrefix() => !engaged;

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

        private static MethodInfo Require(Type type, string name, bool isStatic, params Type[] arguments)
        {
            var method = type.GetMethod(name, Methods, null, arguments, null);
            if (method == null || method.IsStatic != isStatic || method.ReturnType != typeof(void) || method.ContainsGenericParameters)
                throw new NotSupportedException("Unsupported PC writer: " + type.FullName + "." + name);
            return method;
        }

        private const string ObserverId = HarmonyId + ".decode";
        private Harmony observerHarmony;
        private static readonly object decodeLock = new object();
        private static readonly Dictionary<PerfectCullingCrossSceneGroup,int> decodedGroups = new Dictionary<PerfectCullingCrossSceneGroup,int>();
        private static readonly FieldInfo groupCounter = typeof(PerfectCullingCrossSceneGroup).GetField("int_0", Methods);
        private static readonly FieldInfo visibilityLock = typeof(PerfectCullingCrossSceneGroup).GetField("lockUpdateVisibilityQueues", Methods);
        // Typed counter read for DecodeCallbackPostfix, which runs on PC's native decode workers: no boxing, no Unity API. Compiled in Observe.
        private static volatile Func<PerfectCullingCrossSceneGroup,int> groupCounterOf;
        private static readonly Type recomputeType = typeof(PerfectCullingCrossSceneSampler.RecomputeVisibilityJob);
        private static readonly FieldInfo activeCell = typeof(PerfectCullingCrossSceneSampler).GetField("_activeCell", Methods);
        private static int observerEpoch, decodedEpoch, decodedCell = -1;
        private static long decodeGeneration;
        private static Vector3 decodedPosition;
        private static string observerError;
        private static int observerFailureLogged;
        [ThreadStatic] private static bool readingDecode, decodeValid, inflateCompleted;
        [ThreadStatic] private static int readingEpoch, readingCell;
        [ThreadStatic] private static Vector3 readingPosition;
        [ThreadStatic] private static Dictionary<PerfectCullingCrossSceneGroup,int> readingGroups;

        internal void Observe()
        {
            if(observerHarmony!=null)return;
            if(groupCounter==null||groupCounter.FieldType!=typeof(int)||activeCell==null||visibilityLock==null)
                throw new NotSupportedException("Unsupported PC desired visibility counters/observer");
            groupCounterOf=PcGeometryGate.CompileGroupCounter(groupCounter);
            var callback=Require(recomputeType,"DecompressCallback",false,typeof(TemporaryCullingCellData));
            var decompressor=typeof(PerfectCullingCrossSceneSampler).Assembly.GetType("Koenigz.PerfectCulling.EFT.PackedCullingGridData+IndexDataDecompressor",true);
            MethodInfo decode=null;
            foreach(var method in decompressor.GetMethods(Methods))
            {
                var args=method.GetParameters();
                if(method.Name=="DecompressCullingCell"&&args.Length==2&&args[0].ParameterType==typeof(int)&&typeof(Delegate).IsAssignableFrom(args[1].ParameterType))
                    decode=method;
            }
            if(decode==null)throw new NotSupportedException("Unsupported PC cell decoder");
            var inflater=decompressor.GetField("_zStream",Methods)?.FieldType.GetMethod("inflate",Methods,null,new[]{typeof(int)},null);
            if(inflater==null||inflater.ReturnType!=typeof(int))throw new NotSupportedException("Unsupported PC zlib decoder");
            observerHarmony=new Harmony(ObserverId);
            try
            {
                observerHarmony.Patch(decode,prefix:new HarmonyMethod(typeof(PcDynamicGridPassthrough),nameof(DecodePrefix)),
                    postfix:new HarmonyMethod(typeof(PcDynamicGridPassthrough),nameof(DecodePostfix)),
                    finalizer:new HarmonyMethod(typeof(PcDynamicGridPassthrough),nameof(DecodeFinalizer)));
                observerHarmony.Patch(callback,postfix:new HarmonyMethod(typeof(PcDynamicGridPassthrough),nameof(DecodeCallbackPostfix)));
                observerHarmony.Patch(inflater,postfix:new HarmonyMethod(typeof(PcDynamicGridPassthrough),nameof(InflatePostfix)));
            }
            catch { StopObserving();throw; }
        }

        internal static void NewObserver()
        {
            lock(decodeLock)
            {
                unchecked { observerEpoch++; }
                decodedEpoch=-1;decodedCell=-1;decodedGroups.Clear();observerError=null;
            }
        }

        private static void ObserverFailure(string stage,Exception error)
        {
            // Observer failures invalidate only our readiness proof. They must never skip, replace,
            // or throw into the original PC decoder/data callback, including on worker threads.
            readingDecode=false;decodeValid=false;inflateCompleted=false;
            try
            {
                readingGroups?.Clear();
                lock(decodeLock)
                {
                    decodedEpoch=-1;decodedGroups.Clear();
                    observerError="decode observer failed at "+stage;
                }
            }
            catch(Exception) { }
            if(System.Threading.Interlocked.Exchange(ref observerFailureLogged,1)==0)
                Log.Warning("Hi-Z PC decode observer failed open at "+stage+": "+error.GetType().Name+": "+error.Message+"; native PC data continues, desired seed waits or falls back to applied flags.");
        }

        internal static void DecodePrefix(int __0,Delegate __1)
        {
            readingDecode=false;
            try
            {
                // Query decompression uses the same decoder, but does not publish bake-group desired data.
                readingDecode=__1!=null&&__1.Method.DeclaringType==recomputeType;
                if(!readingDecode)return;
                readingGroups??=new Dictionary<PerfectCullingCrossSceneGroup,int>();
                readingGroups.Clear();decodeValid=true;inflateCompleted=false;readingCell=__0;
                readingPosition=((PerfectCullingCrossSceneSampler.RecomputeVisibilityJob)__1.Target).ObservePosition;
                lock(decodeLock)
                {
                    readingEpoch=observerEpoch;
                    decodedEpoch=-1; // An in-flight/failed replacement cannot borrow an earlier successful decode.
                }
            }
            catch(Exception error) { ObserverFailure("decode prefix",error); }
        }

        internal static void InflatePostfix(int __result)
        {
            // Native DecompressCullingCell ignores zlib's return code. Require Z_STREAM_END,
            // not a partial/error stream whose old output buffer could still yield callbacks.
            try { if(readingDecode)inflateCompleted=__result==1; }
            catch(Exception error) { ObserverFailure("inflate postfix",error); }
        }

        internal static void DecodeCallbackPostfix(TemporaryCullingCellData __0)
        {
            if(!readingDecode)return;
            try
            {
                var group=PerfectCullingAdaptiveGrid.Instance.RuntimeGroupMapping[__0.CullingGroupId];
                // RuntimeUpdateVisibilitySetPackedMT swallows invalid-index exceptions. Such a partial
                // update must never certify readiness even when the outer decompressor returns normally.
                var indices=__0.Indices;
                if(indices!=null)
                    for(int i=0;i<indices.Count;i++)
                        if(indices.Buffer[i]>=group.bakeGroups.Length||group.bakeGroups[indices.Buffer[i]]==null)
                        { decodeValid=false;return; }
                lock(visibilityLock.GetValue(group))readingGroups[group]=groupCounterOf(group);
            }
            catch(Exception error) { ObserverFailure("data callback postfix",error); }
        }

        internal static void DecodePostfix()
        {
            if(!readingDecode)return;
            readingDecode=false;
            try
            {
                // Empty payloads emit no callbacks; partial/error inflates never certify readiness.
                if(!decodeValid||!inflateCompleted||readingGroups.Count==0)return;
                lock(decodeLock)
                {
                    if(readingEpoch!=observerEpoch)return;
                    decodedGroups.Clear();
                    foreach(var pair in readingGroups)decodedGroups.Add(pair.Key,pair.Value);
                    decodedEpoch=readingEpoch;decodedCell=readingCell;decodedPosition=readingPosition;
                    decodeGeneration++;observerError=null;
                }
            }
            catch(Exception error) { ObserverFailure("decode postfix",error); }
            finally
            {
                try { readingGroups?.Clear(); }
                catch(Exception error) { ObserverFailure("decode cleanup",error); }
            }
        }

        internal static Exception DecodeFinalizer(Exception __exception)
        {
            try
            {
                if(__exception!=null&&readingDecode)
                {
                    readingDecode=false;readingGroups?.Clear();
                    lock(decodeLock){decodedEpoch=-1;decodedGroups.Clear();}
                }
            }
            catch(Exception error) { ObserverFailure("decode finalizer",error); }
            return __exception;
        }

        // Continuously re-evaluated followers (retained details, uncertain follows, light eligibility) use PC's
        // own rule: RecomputeVisibilityJob keeps a decoded cell's visibility while that cell stays the nearest
        // overlapping one, even when the observer is outside its bounds, so position never gates readiness here.
        // A nearest-cell change shows up as a changed published cell id and invalidates immediately.
        internal static bool DesiredReady(out long generation,out int cell,out string reason)
            => DesiredReadyCore(null,out generation,out cell,out reason);

        // One-shot startup seed: the published cell id may still be stale right after spawn/teleport, so a decode
        // taken at a different observer position is only borrowed while the camera remains inside the active cell.
        internal static bool DesiredReadyAt(Vector3 position,out long generation,out int cell,out string reason)
            => DesiredReadyCore(position,out generation,out cell,out reason);

        private static bool DesiredReadyCore(Vector3? position,out long generation,out int cell,out string reason)
        {
            try
            {
                lock(decodeLock)
                {
                    generation=decodeGeneration;cell=PerfectCullingCrossSceneSampler.CullingCellId;
                    if(decodedEpoch!=observerEpoch){reason=observerError??"no successful decode since gameplay camera activation";return false;}
                    if(cell!=decodedCell){reason="observer cell changed after decode";return false;}
                    if(position.HasValue&&(position.Value-decodedPosition).sqrMagnitude>0.01f)
                    {
                        // Movement inside the already-decoded oriented cell does not require another decode.
                        var current=activeCell.GetValue(null) as CullingCellData;
                        bool inside=false;
                        if(current!=null&&current.RuntimeCellId==cell)current.CellBounds.ClosestPointOriented(position.Value,out inside);
                        if(!inside){reason="observer moved outside decoded cell";return false;}
                    }
                    reason=null;return true;
                }
            }
            catch(Exception error)
            {
                ObserverFailure("readiness",error);
                generation=0;cell=-1;reason="decode observer failed at readiness";return false;
            }
        }

        internal static bool GroupDecoded(PerfectCullingCrossSceneGroup group,int counter)
        {
            try
            {
                lock(decodeLock)return !ReferenceEquals(group,null)&&decodedEpoch==observerEpoch&&decodedGroups.TryGetValue(group,out int decodedCounter)&&decodedCounter==counter;
            }
            catch(Exception error) { ObserverFailure("group readiness",error);return false; }
        }

        internal void StopObserving()
        {
            if(observerHarmony==null)return;
            try
            {
                // Preparation can be cancelled before geometry ownership starts. Settle callbacks
                // there too before removing their detours; no new native jobs are submitted here.
                var job=typeof(PerfectCullingCrossSceneSampler).GetField("_recomputeVisibilityJobHandle",Methods);
                foreach(var sampler in Resources.FindObjectsOfTypeAll<PerfectCullingCrossSceneSampler>())
                    if(PcGeometryGate.SceneObject(sampler)&&job.GetValue(sampler) is Unity.Jobs.JobHandle handle)handle.Complete();
            }
            finally
            {
                try
                {
                    foreach(var method in new List<MethodBase>(observerHarmony.GetPatchedMethods()))
                        observerHarmony.Unpatch(method,HarmonyPatchType.All,ObserverId);
                }
                finally { observerHarmony=null;NewObserver(); }
            }
        }

        internal void Engage()
        {
            if (harmony != null) return;
            if (engaged) throw new InvalidOperationException("PC static-writer interception already belongs to another gate.");
            var targets = Targets();
            harmony = new Harmony(HarmonyId);
            try
            {
                var prefix = new HarmonyMethod(typeof(PcDynamicGridPassthrough), nameof(StaticWriterPrefix)) { priority = Priority.First };
                foreach (var method in targets) harmony.Patch(method, prefix: prefix);
                engaged = true;
            }
            catch
            {
                Release();
                throw;
            }
        }

        internal void Release()
        {
            if (harmony == null) return;
            // Even an unpatch failure must leave vanilla behavior, never a permanent global suppression.
            engaged = false;
            try
            {
                // Remove by owner: HarmonyX UnpatchSelf can remove another owner's shared callback.
                foreach (var method in new List<MethodBase>(harmony.GetPatchedMethods()))
                    harmony.Unpatch(method, HarmonyPatchType.All, HarmonyId);
            }
            finally { harmony = null; }
        }
    }
}
