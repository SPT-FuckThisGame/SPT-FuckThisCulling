using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using HarmonyLib;

namespace FuckThisCulling
{
    internal static class NativeCullingManager
    {
        internal const string HarmonyId=PluginInfo.Guid+".native-culling-manager";
        internal static long SetVisibilityCalls,CustomUpdateCalls,LightCustomUpdateCalls,MirrorMismatches;
        internal static long MirrorMismatchesTotal;
        internal static string Unsupported;
        internal static bool MirrorActive => !ReferenceEquals(mirroredManager,null);
        internal static string Status { get; private set; }="CullingManager measurement off";
        static bool measureUpdateTimings,logUpdateTimings,stateMirrorLoop,validateStateMirrorEveryFrame;
        static bool faulted,resolutionAttempted,mirrorResolutionAttempted,stepMeasuring;
        static string faultReason,mirrorUnsupported;
        static Action<string> logInfo,logError;
        static Harmony harmony;
        static MethodInfo updateMethod;
        static AccessTools.FieldRef<CullingManager,List<int>> activeIndices;
        static AccessTools.FieldRef<CullingManager,CullingManager.CullingObjectData[]> objectsData;
        static AccessTools.FieldRef<CullingLightObject,int> lightIndex,lightCurrent;
        static AccessTools.FieldRef<CullingAdvancedLightObject,int> advancedIndex,advancedCurrent;
        static CullingManager mirroredManager;
        static ICullable[] owner;
        static byte[] kind;
        static bool[] visible,autocull;
        static int[] counter,phase;
        static int validationCursor,mismatchLogLines;
        static long mismatchLogStart;
        const byte Other=0,Plain=1,Light=2,AdvancedLight=3;
        enum Stage { Finish,Apply,Schedule,Complete }
        static Stage stage;
        static long windowStart,frames,finishTicks,applyTicks,scheduleTicks,totalTicks,maxTotalTicks,lightsSeen;
        static int lastActiveCount;

        internal static void Configure(bool measure,bool log,bool mirror,bool validateAll)
        {
            if(measureUpdateTimings==measure&&logUpdateTimings==log&&stateMirrorLoop==mirror&&validateStateMirrorEveryFrame==validateAll)return;
            bool wasMeasuring=measureUpdateTimings||logUpdateTimings;
            if(stateMirrorLoop&&!mirror)Relinquish("mirror disabled");
            measureUpdateTimings=measure;logUpdateTimings=log;stateMirrorLoop=mirror;validateStateMirrorEveryFrame=validateAll;
            bool restart=faulted;faulted=false;faultReason=null;
            if(restart||wasMeasuring!=(measure||log)){ResetWindow(0);stepMeasuring=false;}
            RefreshStatus();
        }
        internal static void Install(Action<string> info,Action<string> error)
        {
            logInfo=info;logError=error;
            if(harmony!=null)return;
            try
            {
                Resolve();
                harmony=new Harmony(HarmonyId);
                harmony.Patch(updateMethod,prefix:new HarmonyMethod(typeof(NativeCullingManager),nameof(Prefix)));
                try
                {
                    ResolveMirror();
                    if(mirrorUnsupported==null)InstallMirrorHooks();
                }
                catch(Exception hookError)
                {
                    Relinquish("mirror hook installation failed");
                    mirrorUnsupported=hookError.Message;
                    // Remove partial mirror hooks without losing the measurement-only interception.
                    harmony.UnpatchSelf();
                    harmony.Patch(updateMethod,prefix:new HarmonyMethod(typeof(NativeCullingManager),nameof(Prefix)));
                }
                RefreshStatus();
            }
            catch(Exception errorOnInstall)
            {
                SetUnsupported(errorOnInstall.Message);
                Uninstall();
                throw;
            }
        }
        internal static void Uninstall()
        {
            Relinquish("uninstall");
            try { harmony?.UnpatchSelf(); }
            finally
            {
                harmony=null;logInfo=null;logError=null;
                ResetWindow(0);stepMeasuring=false;
            }
        }
        internal static void SetUnsupported(string reason)
        {
            Relinquish("unsupported layout");Unsupported=reason;RefreshStatus();
        }
        static void Resolve()
        {
            if(resolutionAttempted)
            {
                if(Unsupported!=null)throw new NotSupportedException(Unsupported);
                return;
            }
            resolutionAttempted=true;
            try
            {
                updateMethod=ExactMethod(typeof(CullingManager),"Update",typeof(void),Type.EmptyTypes);
                activeIndices=AccessTools.FieldRefAccess<CullingManager,List<int>>("_activeSpheresIndices");
                objectsData=AccessTools.FieldRefAccess<CullingManager,CullingManager.CullingObjectData[]>("_objectsData");
                if(activeIndices==null||objectsData==null)throw new NotSupportedException("Unsupported CullingManager private fields");
            }
            catch(Exception error)
            {
                SetUnsupported("CullingManager layout: "+error.Message);
                throw new NotSupportedException(Unsupported,error);
            }
        }
        static void ResolveMirror()
        {
            if(mirrorResolutionAttempted)return;
            mirrorResolutionAttempted=true;
            try
            {
                lightIndex=AccessTools.FieldRefAccess<CullingLightObject,int>("_updateIndex");
                lightCurrent=AccessTools.FieldRefAccess<CullingLightObject,int>("_currentUpdateIndex");
                advancedIndex=AccessTools.FieldRefAccess<CullingAdvancedLightObject,int>("_updateIndex");
                advancedCurrent=AccessTools.FieldRefAccess<CullingAdvancedLightObject,int>("_currentUpdateIndex");
                if(lightIndex==null||lightCurrent==null||advancedIndex==null||advancedCurrent==null)
                    throw new NotSupportedException("missing light counter fields");
            }
            catch(Exception error) { mirrorUnsupported=error.Message; }
        }
        static MethodInfo ExactMethod(Type type,string name,Type result,Type[] arguments)
        {
            var method=type.GetMethod(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly,null,arguments,null);
            if(method==null||method.IsStatic||method.ReturnType!=result||method.ContainsGenericParameters)
                throw new NotSupportedException("Unsupported "+type.Name+"."+name+" signature");
            return method;
        }
        static void InstallMirrorHooks()
        {
            // Resolve the entire contract before installing any observer.
            var setVisibility=ExactMethod(typeof(CullingObject),"SetVisibility",typeof(void),new[]{typeof(bool)});
            var setAutocull=ExactMethod(typeof(CullingObject),"SetAutocullVisibility",typeof(void),new[]{typeof(bool)});
            var register=ExactMethod(typeof(CullingManager),"Register",typeof(int),new[]{typeof(ICullable)});
            var settings=ExactMethod(typeof(CullingManager),"UpdateCullingSettings",typeof(void),new[]{typeof(ICullable),typeof(int)});
            var unregister=ExactMethod(typeof(CullingManager),"Unregister",typeof(void),new[]{typeof(ICullable)});
            var clear=ExactMethod(typeof(CullingManager),"ClearAllData",typeof(void),Type.EmptyTypes);
            harmony.Patch(setVisibility,postfix:new HarmonyMethod(typeof(NativeCullingManager),nameof(ObjectStatePostfix)));
            harmony.Patch(setAutocull,postfix:new HarmonyMethod(typeof(NativeCullingManager),nameof(ObjectStatePostfix)));
            harmony.Patch(register,postfix:new HarmonyMethod(typeof(NativeCullingManager),nameof(RegisterPostfix)));
            harmony.Patch(settings,postfix:new HarmonyMethod(typeof(NativeCullingManager),nameof(SettingsPostfix)));
            harmony.Patch(unregister,prefix:new HarmonyMethod(typeof(NativeCullingManager),nameof(UnregisterPrefix)));
            harmony.Patch(clear,prefix:new HarmonyMethod(typeof(NativeCullingManager),nameof(ClearPrefix)));
        }
        static bool Prefix(CullingManager __instance)
        {
            if(!(measureUpdateTimings||logUpdateTimings||stateMirrorLoop)||faulted||Unsupported!=null)return true;
            stage=Stage.Finish;
            try { Step(__instance,stateMirrorLoop,validateStateMirrorEveryFrame,measureUpdateTimings||logUpdateTimings); }
            catch(Exception error)
            {
                Fault(stage+": "+error.Message,error);
                if(stage==Stage.Finish||stage==Stage.Apply)
                {
                    try { __instance.ScheduleCullingJobs(); }
                    catch(Exception) { /* The interception fault has already been reported once. */ }
                }
            }
            return false;
        }

        // Native field/list re-reads across callbacks are deliberate: setters can change membership.
        internal static void Step(CullingManager manager,bool mirror,bool validateAll,bool measure)
        {
            try { StepCore(manager,mirror,validateAll,measure); }
            catch(Exception error) { Fault(stage+": "+error.Message,error);throw; }
        }
        static void StepCore(CullingManager manager,bool mirror,bool validateAll,bool measure)
        {
            stage=Stage.Finish;Resolve();
            if(mirror)ResolveMirror();
            mirror=mirror&&!faulted&&mirrorUnsupported==null;
            if(!mirror)Relinquish("native Update");
            else if(!ReferenceEquals(mirroredManager,manager))Relinquish("manager changed");
            long start=measure?Stopwatch.GetTimestamp():0;
            if(measure&&!stepMeasuring){ResetWindow(start);stepMeasuring=true;}
            else if(!measure&&stepMeasuring){ResetWindow(0);stepMeasuring=false;RefreshStatus();}
            manager.FinishCullingJob();
            long finished=measure?Stopwatch.GetTimestamp():0;
            stage=Stage.Apply;
            // Both fields are readonly; retain their containers, but re-read entries after callbacks.
            var active=activeIndices(manager);
            var data=objectsData(manager);
            if(mirror)
            {
                EnsureMirror(manager,data);
                ValidateMirror(data,validateAll,measure);
            }
            int count=active.Count;
            bool hasManager=mirror&&(bool)CullingManager.Instance;
            long lights=0;
            for(int i=0;i<count;i++)
            {
                int slot=active[i];
                if(mirror&&ReferenceEquals(mirroredManager,manager))ApplyMirror(manager,data,slot,hasManager,measure,ref lights);
                else ApplyNative(data,slot,measure,ref lights);
            }
            long applied=measure?Stopwatch.GetTimestamp():0;
            stage=Stage.Schedule;manager.ScheduleCullingJobs();stage=Stage.Complete;
            if(!measure)return;
            long scheduled=Stopwatch.GetTimestamp(),total=scheduled-start;
            frames++;finishTicks+=finished-start;applyTicks+=applied-finished;scheduleTicks+=scheduled-applied;totalTicks+=total;
            if(total>maxTotalTicks)maxTotalTicks=total;
            lastActiveCount=count;lightsSeen+=lights;
            if(scheduled-windowStart>=Stopwatch.Frequency)CloseWindow(scheduled);
        }
        static byte Classify(ICullable obj)
        {
            if(ReferenceEquals(obj,null))return Other;
            var type=obj.GetType();
            if(type==typeof(CullingLightObject)||type==typeof(CullingLightObjectInverse))return Light;
            if(type==typeof(CullingAdvancedLightObject))return AdvancedLight;
            if(type==typeof(CullingObject)||type==typeof(FollowerCullingObject))return Plain;
            return Other;
        }
        static void ApplyNative(CullingManager.CullingObjectData[] data,int slot,bool measure,ref long lights)
        {
            ref var entry=ref data[slot];
            var obj=entry.CullingObject;
            if(measure&&IsLight(Classify(obj)))lights++;
            obj.SetVisibility(entry.JobVisibilityFlag);
            if(measure)SetVisibilityCalls++;
            entry.VisibilityData.InOpticFructum=false;
            NativeCustomUpdate(data,slot,measure);
        }
        static bool IsLight(byte value) { return value==Light||value==AdvancedLight; }
        static void NativeCustomUpdate(CullingManager.CullingObjectData[] data,int slot,bool measure)
        {
            ref var entry=ref data[slot];
            if(!entry.CullingObject.IsAutocullVisible)return;
            var obj=entry.CullingObject;
            bool isLight=measure&&IsLight(Classify(obj));
            obj.CustomUpdate();
            if(measure){CustomUpdateCalls++;if(isLight)LightCustomUpdateCalls++;}
        }
        static void EnsureMirror(CullingManager manager,CullingManager.CullingObjectData[] data)
        {
            int length=data.Length;
            if(ReferenceEquals(mirroredManager,manager)&&owner.Length==length)return;
            Relinquish("storage changed");
            owner=new ICullable[length];kind=new byte[length];visible=new bool[length];autocull=new bool[length];
            counter=new int[length];phase=new int[length];mirroredManager=manager;validationCursor=0;
            for(int slot=0;slot<length;slot++)SyncSlot(data,slot);
        }
        static void SyncSlot(CullingManager.CullingObjectData[] data,int slot)
        {
            var obj=data[slot].CullingObject;
            bool same=ReferenceEquals(owner[slot],obj);
            if(!same)FlushSlot(slot);
            byte type=Classify(obj);
            owner[slot]=obj;kind[slot]=type;
            if(type==Other){visible[slot]=autocull[slot]=false;counter[slot]=phase[slot]=0;return;}
            var culling=(CullingObject)obj;
            visible[slot]=culling.IsVisible;autocull[slot]=culling.IsAutocullVisible;
            if(type==Light)
            {
                var light=(CullingLightObject)obj;
                if(!same)counter[slot]=lightCurrent(light);
                phase[slot]=lightIndex(light);
            }
            else if(type==AdvancedLight)
            {
                var light=(CullingAdvancedLightObject)obj;
                if(!same)counter[slot]=advancedCurrent(light);
                phase[slot]=advancedIndex(light);
            }
        }
        static void ApplyMirror(CullingManager manager,CullingManager.CullingObjectData[] data,int slot,bool hasManager,bool measure,ref long lights)
        {
            ref var entry=ref data[slot];
            if(!ReferenceEquals(owner[slot],entry.CullingObject))SyncSlot(data,slot);
            byte type=kind[slot];
            if(measure&&IsLight(type))lights++;
            bool flag=entry.JobVisibilityFlag;
            if(type==Other||flag!=visible[slot])
            {
                entry.CullingObject.SetVisibility(flag);
                if(measure)SetVisibilityCalls++;
                if(!ReferenceEquals(mirroredManager,manager))
                {
                    entry.VisibilityData.InOpticFructum=false;
                    NativeCustomUpdate(data,slot,measure);return;
                }
                // Also supports direct Step without installed observers.
                if(!ReferenceEquals(owner[slot],entry.CullingObject))SyncSlot(data,slot);
                else if(kind[slot]!=Other)
                {
                    var culling=(CullingObject)owner[slot];
                    visible[slot]=culling.IsVisible;autocull[slot]=culling.IsAutocullVisible;
                }
            }
            entry.VisibilityData.InOpticFructum=false;
            type=kind[slot];
            if(type==Other){NativeCustomUpdate(data,slot,measure);return;}
            if(!autocull[slot])return;
            if(type==Plain)
            {
                owner[slot].CustomUpdate();
                if(measure)CustomUpdateCalls++;
                return;
            }
            if(type==Light&&!hasManager)return;
            int previous=counter[slot],next=(previous+1)%20;
            counter[slot]=next;
            if(next!=phase[slot])return;
            var obj=owner[slot];
            if(type==Light)lightCurrent((CullingLightObject)obj)=previous;
            else advancedCurrent((CullingAdvancedLightObject)obj)=previous;
            obj.CustomUpdate();
            if(measure){CustomUpdateCalls++;LightCustomUpdateCalls++;}
            int actual=type==Light?lightCurrent((CullingLightObject)obj):advancedCurrent((CullingAdvancedLightObject)obj);
            if(actual!=next)throw new InvalidOperationException("State mirror light counter diverged at slot "+slot);
        }
        static void ValidateMirror(CullingManager.CullingObjectData[] data,bool all,bool measure)
        {
            int length=owner.Length,remaining=all?length:Math.Min(32,length);
            for(int i=0;i<remaining;i++)
            {
                int slot=validationCursor;
                validationCursor=(validationCursor+1)%length;
                if(!ReferenceEquals(owner[slot],data[slot].CullingObject)){SyncSlot(data,slot);continue;}
                if(kind[slot]==Other)continue;
                var obj=(CullingObject)owner[slot];
                if(visible[slot]==obj.IsVisible&&autocull[slot]==obj.IsAutocullVisible)continue;
                MirrorMismatchesTotal++;if(measure)MirrorMismatches++;
                SyncSlot(data,slot);
                long now=Stopwatch.GetTimestamp();
                if(!measure&&(mismatchLogStart==0||now-mismatchLogStart>=Stopwatch.Frequency)){mismatchLogStart=now;mismatchLogLines=0;}
                if(mismatchLogLines<5)
                {
                    mismatchLogLines++;
                    logInfo?.Invoke("CullingManager state mirror mismatch: "+obj.name+" slot="+slot);
                }
            }
        }
        static void FlushSlot(int slot)
        {
            if(!IsLight(kind[slot]))return;
            var obj=owner[slot];
            if(ReferenceEquals(obj,null)||!((UnityEngine.Object)obj))return;
            if(kind[slot]==Light)lightCurrent((CullingLightObject)obj)=counter[slot];
            else advancedCurrent((CullingAdvancedLightObject)obj)=counter[slot];
        }
        internal static void Relinquish(string reason)
        {
            if(!MirrorActive)return;
            Exception failure=null;
            for(int slot=0;slot<owner.Length;slot++)
            {
                try { FlushSlot(slot); }
                catch(Exception error) { if(failure==null)failure=error; }
            }
            mirroredManager=null;owner=null;kind=null;visible=null;autocull=null;counter=null;phase=null;validationCursor=0;
            if(failure!=null)Fault("relinquishing mirror ("+reason+")",failure);
        }
        static void ObjectStatePostfix(CullingObject __instance)
        {
            if(!MirrorActive)return;
            try
            {
                int slot=__instance.Index;
                if((uint)slot>=(uint)owner.Length||!ReferenceEquals(owner[slot],__instance))return;
                visible[slot]=__instance.IsVisible;autocull[slot]=__instance.IsAutocullVisible;
            }
            catch(Exception error) { Fault("object state observer",error); }
        }
        static void RegisterPostfix(CullingManager __instance,int __result)
        {
            if(!ReferenceEquals(mirroredManager,__instance))return;
            try { if(__result>=0)SyncSlot(objectsData(__instance),__result); }
            catch(Exception error) { Fault("registration observer",error); }
        }
        static void SettingsPostfix(CullingManager __instance,int __1)
        {
            if(!ReferenceEquals(mirroredManager,__instance))return;
            try { SyncSlot(objectsData(__instance),__1); }
            catch(Exception error) { Fault("settings observer",error); }
        }
        static void UnregisterPrefix(CullingManager __instance,ICullable __0)
        {
            if(!ReferenceEquals(mirroredManager,__instance))return;
            try
            {
                int slot=__0.Index;
                if((uint)slot>=(uint)owner.Length||!ReferenceEquals(owner[slot],__0))return;
                FlushSlot(slot);owner[slot]=null;kind[slot]=Other;visible[slot]=autocull[slot]=false;counter[slot]=phase[slot]=0;
            }
            catch(Exception error) { Fault("unregistration observer",error); }
        }
        static void ClearPrefix(CullingManager __instance)
        {
            if(!ReferenceEquals(mirroredManager,__instance))return;
            try { Relinquish("manager cleared"); }
            catch(Exception error) { Fault("clear observer",error); }
        }
        static void Fault(string reason,Exception error)
        {
            bool first=!faulted;faulted=true;
            if(first)faultReason=reason;
            Relinquish("fault");
            if(!first)return;
            ResetWindow(0);stepMeasuring=false;RefreshStatus();
            try { logError?.Invoke("CullingManager interception faulted; using native Update until a toggle changes: "+error); }
            catch(Exception) { /* Observers must never throw into EFT. */ }
        }
        static void ResetWindow(long start)
        {
            windowStart=start;frames=finishTicks=applyTicks=scheduleTicks=totalTicks=maxTotalTicks=lightsSeen=0;lastActiveCount=0;
            SetVisibilityCalls=CustomUpdateCalls=LightCustomUpdateCalls=MirrorMismatches=0;
            mismatchLogLines=0;mismatchLogStart=start;
        }
        static void CloseWindow(long now)
        {
            double ms=1000.0/Stopwatch.Frequency,perFrame=ms/frames;
            Status=string.Format(CultureInfo.InvariantCulture,
                "CullingManager {0:F2}s {1}f n={2} lights={3:F0} ms/frame total={4:F3} (max {5:F3}) finish={6:F3} apply={7:F3} schedule={8:F3} | setVis {9} | customUpdate {10} (lights {11}) | mirror {12} mismatches {13}",
                (double)(now-windowStart)/Stopwatch.Frequency,frames,lastActiveCount,(double)lightsSeen/frames,totalTicks*perFrame,maxTotalTicks*ms,
                finishTicks*perFrame,applyTicks*perFrame,scheduleTicks*perFrame,SetVisibilityCalls,CustomUpdateCalls,LightCustomUpdateCalls,
                MirrorActive?"on":"off",MirrorMismatches)+Reasons();
            ResetWindow(now);
            if(logUpdateTimings)logInfo?.Invoke(Status);
        }
        static string Reasons()
        {
            return (Unsupported==null?"":" | unsupported: "+Unsupported)
                +(mirrorUnsupported==null?"":" | state mirror unsupported: "+mirrorUnsupported)
                +(faulted?" | faulted: "+faultReason:"");
        }
        static void RefreshStatus()
        {
            Status=(Unsupported!=null||faulted||!(measureUpdateTimings||logUpdateTimings)?"CullingManager measurement off":"CullingManager measuring; waiting for a 1 s Update window")
                +" | mirror "+(MirrorActive?"on":"off")+Reasons();
        }
    }
}
