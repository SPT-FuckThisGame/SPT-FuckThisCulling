using System;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FuckThisCulling
{
    public enum DistantDetailPolicy { Conservative, TinyProjectedBounds, TinyBoundsAndTinyVisibilityHoles }
    // Numeric values are persisted in runtime metrics and frame CSV captures.
    internal enum TestMode { A=0, D=3 }
    [BepInPlugin(PluginInfo.Guid,PluginInfo.Name,PluginInfo.Version)]
    [BepInDependency(FtfxActorMask.PluginGuid,BepInDependency.DependencyFlags.SoftDependency)]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        internal ConfigEntry<bool> IncludePanes,KeepShadows,GpuTimers,CoverJitterCycle,FlipDepthY,OrientedBounds;
        internal ConfigEntry<float> BoundsScale,BoundsPadding,StaticBoundsPadding,PreservedShadowMinDiameter,MotionDistance,MotionAngle,DepthBias,DepthBiasMaxMetres;
        internal ConfigEntry<int> MaxAge,StableQueries;
        internal ConfigEntry<int> HideBudget,HideQueueVisitBudget,StartupMaxNewHidesPerFrame,MaxExternalStatusChecksPerFrame;
        internal ConfigEntry<float> StartupHideWarmupSeconds;
        internal ConfigEntry<bool> CullLoot,CullMovables,CullWindows,SmallObjectDistanceCull;
        internal ConfigEntry<int> DynamicReserve,MaxUnownedDynamicRefreshesPerFrame;
        internal ConfigEntry<float> MaxDynamicAuditMilliseconds;
        internal ConfigEntry<bool> SlowUnsupportedRecovery;
        internal ConfigEntry<float> ColdRecoverySweepSeconds,ColdRecoveryPauseSeconds;
        internal ConfigEntry<float> SmallObjectDiameter,SmallObjectDistance;
        internal ConfigEntry<DistantDetailPolicy> DetailPolicy;
        internal ConfigEntry<float> DetailDistance,DetailDiameter,DetailVisibleArea,HeldGlimpseArea;
        internal ConfigEntry<float> DecalVisibleSharePercent,DecalMinimumDistanceMetres;
        internal ConfigEntry<float> NearZoneDistance,NearZoneSidePadding,NearZoneBandBelow,NearZoneBandAbove;
        internal ConfigEntry<float> NearIgnoreDepth,NearIgnoreWidth,NearIgnoreHeight;
        internal ConfigEntry<bool> IgnoreActors;
        internal ConfigEntry<bool> StabilizeTinyHoles;
        internal ConfigEntry<bool> DisableHiddenLodGroups,OffscreenBehindHides;
        internal ConfigEntry<int> OffscreenBehindHidesPerFrame;
        internal ConfigEntry<float> OffscreenBehindMinDistanceMetres;
        ConfigEntry<bool> overlaySetting;
        internal TestMode Mode { get; private set; }
        internal bool DebugVisible=>debugSetting.Value;
        internal bool SuppressionMode=>Mode==TestMode.D;
        internal int NativeJitterPhases=>UnityEngine.Rendering.PostProcessing.TemporalAntialiasing.k_SampleCount;
        internal int NativeJitterCycleFrames=>JitterConfirmation.NativeSpan(UnityEngine.Rendering.PostProcessing.TemporalAntialiasing.k_SampleCount,UnityEngine.Rendering.PostProcessing.TemporalAntialiasing.JitterSamplesGeneratorRepeatCount);
        internal int RequiredConfirmation=>JitterConfirmation.Required(StableQueries.Value,CoverJitterCycle.Value,UnityEngine.Rendering.PostProcessing.TemporalAntialiasing.k_SampleCount,UnityEngine.Rendering.PostProcessing.TemporalAntialiasing.JitterSamplesGeneratorRepeatCount);
        internal bool RaidReady=>TryLiveRaid(out _,out var status)&&status==GameStatus.Started;
        GameWorld engineWorld;
        internal bool EngineLive
        {
            get
            {
                return TryLiveRaid(out var current,out var status)&&ReferenceEquals(current,engineWorld)&&
                    (status==GameStatus.Running||status==GameStatus.Started)&&gate.TopologyValid;
            }
        }
        bool TryLiveRaid(out GameWorld current,out GameStatus status)
        {
            current=null;status=default;
            try
            {
                if(!Singleton<GameWorld>.Instantiated||!Singleton<AbstractGame>.Instantiated)return false;
                current=Singleton<GameWorld>.Instance;var game=Singleton<AbstractGame>.Instance;
                if(current==null||game==null||current.MainPlayer==null||current.MainPlayer.HealthController?.IsAlive!=true)return false;
                status=game.Status;return true;
            }
            catch(Exception error){Log.InfoOnce("plugin.live-raid","Live raid state probe failed; treating the raid as not live: "+error.Message);return false;}
        }
        internal static bool ActivationWindow(bool started,bool running,bool countdownAvailable,bool countdown)
            =>started||running&&countdownAvailable&&countdown;
        internal bool ActivationReady
        {
            get
            {
                if(!TryLiveRaid(out var current,out var status)||!ReferenceEquals(current,world)||!TryPreparationCamera(out var main))return false;
                bool window;
                if(status==GameStatus.Started)window=ActivationWindow(true,false,false,false);
                else
                {
                    if(status!=GameStatus.Running)return false;
                    bool available=true,countdown=false;
                    try { countdown=CountdownReady(current,main); }
                    catch { available=false; } // Missing optional contracts retain the Started path.
                    window=ActivationWindow(false,true,available,countdown);
                }
                // While waiting, vanilla samplers and renderer queues continue normally between Updates.
                double windowStart=double.IsNaN(startupCountdown)?startupStarted:double.IsNaN(startupStarted)?startupCountdown:Math.Min(startupCountdown,startupStarted);
                return window&&gate.SeedReady(Time.realtimeSinceStartupAsDouble,main,windowStart);
            }
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static bool CountdownReady(GameWorld current,Camera main)
        {
            if(!Singleton<AbstractGame>.Instantiated||
                !EFT.CameraControl.CameraManager.Exist||!Singleton<EFT.CameraControl.PlayerCameraController>.Instantiated)return false;
            var manager=EFT.CameraControl.CameraManager.Instance;
            var controller=Singleton<EFT.CameraControl.PlayerCameraController>.Instance;
            var screens=EFT.UI.Screens.EftScreenManager.Instance;
            return manager!=null&&manager.IsActive&&manager.Camera!=null&&manager.Camera==main&&controller!=null&&
                controller.Player==current.MainPlayer&&controller.Camera==main&&screens!=null&&
                screens.CheckCurrentScreen(EFT.UI.Screens.EEftScreenType.FinalCountdown);
        }
        internal bool TryPreparationCamera(out Camera gameplay)
        {
            gameplay=null;
            try
            {
                // Camera.main can briefly select an optic/menu camera. Prefer the
                // controller/manager agreement used by both LocalGame and Fika CoopGame.
                Camera main=null;
                if(EFT.CameraControl.CameraManager.Exist&&Singleton<EFT.CameraControl.PlayerCameraController>.Instantiated)
                {
                    var manager=EFT.CameraControl.CameraManager.Instance;
                    var controller=Singleton<EFT.CameraControl.PlayerCameraController>.Instance;
                    if(manager!=null&&controller!=null&&manager.Camera==controller.Camera&&
                        world!=null&&controller.Player==world.MainPlayer)main=manager.Camera;
                }
                if(main==null)main=Camera.main;
                if(main==null||main.name!="FPS Camera"||!main.isActiveAndEnabled)return false;
                gameplay=main;return true;
            }
            catch(Exception error){Log.InfoOnce("plugin.preparation-camera","Gameplay camera probe failed; treating it as unavailable: "+error.Message);return false;}
        }
        internal bool LootPreparationReady
        {
            get
            {
                if(!TryLiveRaid(out var current,out var status)||!ReferenceEquals(current,world))return false;
                if(status==GameStatus.Started)return true;
                try { return ActiveRaidCamera(current); }
                catch(Exception error){Log.InfoOnce("plugin.loot-camera","Raid camera probe failed; loot preparation waits for the Started path: "+error.Message);return false;}
            }
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static bool ActiveRaidCamera(GameWorld current)
        {
            if(!EFT.CameraControl.CameraManager.Exist||!Singleton<EFT.CameraControl.PlayerCameraController>.Instantiated)return false;
            var manager=EFT.CameraControl.CameraManager.Instance;var controller=Singleton<EFT.CameraControl.PlayerCameraController>.Instance;
            return manager!=null&&manager.IsActive&&manager.Camera!=null&&manager.Camera.gameObject.activeInHierarchy&&
                controller!=null&&controller.Player==current.MainPlayer&&controller.Camera==manager.Camera&&Camera.main==manager.Camera;
        }
        internal ComputeShader PrepareShader()
        {
            if(shader!=null)return shader;
            if(bundle==null)bundle=AssetBundle.LoadFromFile(Path.Combine(Directory,"fuckthisculling"));
            if(bundle==null)throw new InvalidOperationException("Cannot load fuckthisculling compute bundle");
            shader=bundle.LoadAsset<ComputeShader>("Assets/Editor/FuckThisCullingBuild/Visibility.compute");
            if(shader==null)throw new InvalidOperationException("Compute shader absent from runtime bundle");
            return shader;
        }
        // Optional: a missing or unsupported actor mask shader only disables the IgnoreActors feature (fail-open to today's behaviour); logged once.
        internal Shader ActorMaskShader
        {
            get
            {
                if(actorMaskShaderResolved)return actorMaskShader;
                actorMaskShaderResolved=true;
                if(!TryStart("Actor mask shader",ResolveActorMaskShader))actorMaskShader=null;
                return actorMaskShader;
            }
        }
        // An unsupported CullingManager layout is an expected outcome (Install has already marked it unsupported); anything else is a defect and reaches TryStart.
        static void StartNativeCullingManager()
        {
            try { NativeCullingManager.Install(); }
            catch(NotSupportedException error){Log.Warning("Native CullingManager interception unavailable; leaving native Update untouched: "+error.Message);}
        }
        void ResolveActorMaskShader()
        {
            PrepareShader();
            actorMaskShader=bundle.LoadAsset<Shader>("Assets/Editor/FuckThisCullingBuild/ActorMask.shader");
            if(actorMaskShader==null)Log.Warning("Actor mask shader absent from the runtime bundle; IgnoreActors has no effect. Rebuild assets.");
            else if(!actorMaskShader.isSupported){Log.Warning("Actor mask shader unsupported on this device; IgnoreActors has no effect.");actorMaskShader=null;}
        }
        internal string Directory { get; private set; }
        readonly PcGeometryGate gate=new PcGeometryGate();
        VisibilityEngine engine; GameWorld world; Camera camera; AssetBundle bundle; ComputeShader shader; Shader actorMaskShader; bool actorMaskShaderResolved;
        string notice="Hi-Z culling off; enable it in the BepInEx Controls menu"; float nextOverlay;
        bool shuttingDown; Benchmark benchmark;
        double startupWorldSeen=double.NaN,startupRunning=double.NaN,startupPrepStart=double.NaN;
        double startupLootReady=double.NaN,startupCameraActive=double.NaN,startupCountdown=double.NaN;
        double startupStarted=double.NaN,startupPrepComplete=double.NaN,startupHandoffStart=double.NaN,startupActive=double.NaN;
        bool startupHandoffLoading;
        long startupHandoffClock;
        bool startupStepA;
        internal static string StartupNumber(double value)=>value.ToString("F1",System.Globalization.CultureInfo.InvariantCulture);
        string StartupOffset(double value)=>double.IsNaN(value)||double.IsNaN(startupRunning)?"n/a":"+"+StartupNumber(value-startupRunning);
        void ObserveStartupEvent(ref double stamp,string name,double now)
        {
            if(!double.IsNaN(stamp))return;
            stamp=now;
            if(hiZSetting.Value)Log.Debug($"Hi-Z startup event: {name} at {StartupOffset(now)} s after Running (realtime {StartupNumber(now)} s)");
        }
        void ObserveStartup(GameWorld current)
        {
            if(current==null)return;
            double now=Time.realtimeSinceStartupAsDouble;
            ObserveStartupEvent(ref startupWorldSeen,"GameWorld seen",now);
            if((double.IsNaN(startupRunning)||double.IsNaN(startupStarted))&&
                Singleton<AbstractGame>.Instantiated&&Singleton<AbstractGame>.Instance!=null)
            {
                var status=Singleton<AbstractGame>.Instance.Status;
                if(status==GameStatus.Running)ObserveStartupEvent(ref startupRunning,"Status Running",now);
                if(status==GameStatus.Started)ObserveStartupEvent(ref startupStarted,"Status Started",now);
            }
            if(double.IsNaN(startupLootReady)&&LootPreparationReady)ObserveStartupEvent(ref startupLootReady,"loot ready",now);
            bool gameplayActive=false;
            try { gameplayActive=ActiveRaidCamera(current); }
            catch { } // Optional camera contracts retain the timeout/Started path.
            if(gameplayActive)
            {
                ObserveStartupEvent(ref startupCameraActive,"gameplay camera active",now);
                if(hiZSetting.Value&&engine==null&&TryPreparationCamera(out var gameplay))gate.ObserveGameplayCamera(gameplay);
            }
            if(double.IsNaN(startupCountdown))
            {
                try
                {
                    if(TryPreparationCamera(out var main)&&CountdownReady(current,main))
                        ObserveStartupEvent(ref startupCountdown,"countdown screen",now);
                }
                catch { } // Missing optional UI contracts retain the Started path.
            }
        }
        void ClearStartupAttempt()
        {
            startupPrepStart=startupPrepComplete=startupHandoffStart=startupActive=double.NaN;
            startupHandoffLoading=false;startupHandoffClock=0;startupStepA=false;
        }
        void ResetStartupTimeline()
        {
            ClearStartupAttempt();
            startupWorldSeen=startupRunning=startupLootReady=startupCameraActive=startupCountdown=startupStarted=double.NaN;
        }
        internal void LogStartupRestart(string reason)
        {
            Log.Debug($"Hi-Z startup restart: {reason}; redoing phases [all]; progress before restart {preparation?.Phase??"inactive"} {StartupNumber(preparation?.TotalMs??0)} ms; elapsed since Running {StartupOffset(Time.realtimeSinceStartupAsDouble)} s");
            startupPrepComplete=double.NaN;preparationReported=false;
        }
        internal void LogStartupPhaseRestart(string source,string detail,string phases,string phase,double milliseconds)
        {
            Log.Debug($"Hi-Z startup restart: {source} ({detail}); redoing phases [{phases}]; progress before restart {phase} {StartupNumber(milliseconds)} ms");
        }
        void LogStartupStep(string step,double milliseconds,string phases)
        {
            Log.Debug($"Hi-Z startup step {step}: {StartupNumber(milliseconds)} ms [{phases}] at {StartupOffset(Time.realtimeSinceStartupAsDouble)} s after Running");
        }
        void LogStartupPreparationComplete()
        {
            startupPrepComplete=Time.realtimeSinceStartupAsDouble;
            string countdown=double.IsNaN(startupCountdown)?"not seen yet":"seen at "+StartupOffset(startupCountdown)+" s";
            string started=double.IsNaN(startupStarted)?"not yet":"at "+StartupOffset(startupStarted)+" s";
            Report($"Hi-Z startup: preparation complete at {StartupOffset(startupPrepComplete)} s after Running ({StartupNumber(startupPrepComplete-startupPrepStart)} s wall, {StartupNumber(preparation.TotalMs)} ms CPU, {preparation.Frames} frames, avg {StartupNumber(preparation.TotalMs/Math.Max(1,preparation.Frames))} ms/frame); phases [{preparation.PhaseTimeline}]; countdown {countdown}; started {started}");
            Log.Debug($"Hi-Z startup step costs: [{preparation.StepCostSummary}]");
        }
        void LogStartupActive(VisibilityEngine.StartupPreparation pending)
        {
            startupActive=Time.realtimeSinceStartupAsDouble;
            string relative=double.IsNaN(startupStarted)?"before raid start":StartupNumber(startupActive-startupStarted)+" s after raid start";
            Log.Debug($"Hi-Z startup timeline: running={StartupOffset(startupRunning)} s, prepStart={StartupOffset(startupPrepStart)}, lootReady={StartupOffset(startupLootReady)}, cameraActive={StartupOffset(startupCameraActive)}, countdown={StartupOffset(startupCountdown)}, prepComplete={StartupOffset(startupPrepComplete)}, handoffStart={StartupOffset(startupHandoffStart)} ({(startupHandoffLoading?"loading":"raid")}), started={StartupOffset(startupStarted)}, active={StartupOffset(startupActive)}; Hi-Z active {relative}; handoff {StartupNumber(startupActive-startupHandoffStart)} s wall, {pending.HandoffFrames} cursor advances, {StartupNumber(pending.HandoffCpuMs)} ms CPU");
        }
        VisibilityEngine.StartupPreparation preparation;
        bool preparationReported;
        void CancelPreparation(string reason="startup preparation cancelled")
        {
            var pending=preparation;
            if(pending!=null){LogStartupRestart(reason);ClearStartupAttempt();}
            preparation=null;preparationReported=false;
            try { pending?.Cancel(); }
            finally
            {
                if(engine==null)engineWorld=null;
                if(engine==null&&bundle!=null){var saved=bundle;bundle=null;shader=null;saved.Unload(true);}
            }
        }
        static void DrainStartup(System.Collections.IEnumerator work)
        {
            try { while(work.MoveNext()) { } }
            finally { (work as IDisposable)?.Dispose(); }
        }
        void FinishStartupHandoff()
        {
            var pending=preparation;
            VisibilityEngine active;
            do { active=pending.AdvanceHandoff(double.PositiveInfinity); }
            while(active==null&&!pending.Cancelled&&pending.Phase!="WaitCamera");
            if(active==null)return;
            engine=active;preparation=null;preparationReported=false;Mode=TestMode.D;
            double elapsed=(System.Diagnostics.Stopwatch.GetTimestamp()-startupHandoffClock)*1000d/System.Diagnostics.Stopwatch.Frequency;
            LogStartupStep("C",elapsed,pending.HandoffTotals);
            LogStartupActive(pending);
            Log.Info($"Hi-Z activation: preparation={pending.TotalMs:F1} ms, candidates={pending.HandoffCandidateCount} [{pending.PhaseTotals}]; switch [{pending.HandoffTotals}] ms");
            Report("Hi-Z culling on; PC static geometry writers suppressed; PC dynamic grid kept live for bot/player culling; "+gate.Status+engine.DisabledLodStatus);
            LogConfigurationMenuState("Hi-Z culling on");
        }
        void AdvancePreparation()
        {
            if(!hiZSetting.Value)
            {
                if(preparation!=null){CancelPreparation("Hi-Z disabled");notice="Hi-Z culling off; vanilla Perfect Culling";}
                return;
            }
            if(engine!=null)return;
            if(preparation?.IsHandoff==true){FinishStartupHandoff();return;}
            // Running starts before SpawnLoot; the preparation's loot phase waits
            // for the activated gameplay camera before scanning spawned owners.
            if(world==null||!Singleton<AbstractGame>.Instantiated||world.MainPlayer?.HealthController?.IsAlive==false)return;
            var game=Singleton<AbstractGame>.Instance;
            if(game==null)return;
            var status=game.Status;
            if(status!=GameStatus.Running&&status!=GameStatus.Started){CancelPreparation("raid status left Running/Started");return;}
            if(preparation==null)
            {
                bool locations=false;
                for(int i=0;i<SceneManager.sceneCount;i++)if(VisibilityEngine.StartupPreparation.LocationScene(SceneManager.GetSceneAt(i))){locations=true;break;}
                if(!locations)return;
                ClearStartupAttempt();startupPrepStart=Time.realtimeSinceStartupAsDouble;
                Log.Debug($"Hi-Z startup event: preparation start at {StartupOffset(startupPrepStart)} s after Running (realtime {StartupNumber(startupPrepStart)} s)");
                preparation=new VisibilityEngine.StartupPreparation(this,gate);
                for(int i=0;i<SceneManager.sceneCount;i++)preparation.AddScene(SceneManager.GetSceneAt(i));
                Report("Hi-Z preparing: vanilla Perfect Culling remains active");
            }
            preparation.ObserveMutations();
            if(startupStepA&&preparation.Phase=="WaitLoot"&&(!LootPreparationReady||!TryPreparationCamera(out _)))return;
            var stepClock=System.Diagnostics.Stopwatch.StartNew();
            preparation.Advance(double.PositiveInfinity);
            if(!startupStepA)
            {
                startupStepA=true;LogStartupStep("A",stepClock.Elapsed.TotalMilliseconds,preparation.TakeStepPhaseTotals());
                return; // A and B are deliberately separate blocking Updates.
            }
            if(preparation.Complete&&!preparationReported)
            {
                preparationReported=true;
                LogStartupStep("B",stepClock.Elapsed.TotalMilliseconds,preparation.TakeStepPhaseTotals());
                LogStartupPreparationComplete();
            }
        }
        void Awake()
        {
            Directory=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            BindSettings();
            Log.Init(Logger,()=>DebugLogging.Value);
            TryStart("Native CullingManager interception",StartNativeCullingManager);
            TryStart("Benchmark",()=>benchmark=new Benchmark(this));
            foreach(var setting in new[]{CullLoot,CullMovables,CullWindows,IncludePanes})
                setting.SettingChanged+=(_,__)=>coveragePolicyChanged=true;
            DetailPolicy.SettingChanged+=(_,__)=>coveragePolicyChanged=true;
            foreach(var setting in new[]{DetailDistance,DetailDiameter,DetailVisibleArea,HeldGlimpseArea})
                setting.SettingChanged+=(_,__)=>coveragePolicyChanged=true;
            SceneManager.sceneUnloaded+=SceneUnloaded;SceneManager.sceneLoaded+=SceneLoaded;
            Log.Info(PluginInfo.Name+" "+PluginInfo.Version+" loaded; Hi-Z culling "+(hiZSetting.Value?"enabled":"off")+".");
            Report(PluginInfo.Name+" "+PluginInfo.Version+" loaded; Hi-Z culling "+(hiZSetting.Value?"enabled: registers the map while the raid loads, adds loot when it is spawned, switches on at the deployment countdown from Perfect Culling's computed visibility":"off")+". Toggle in BepInEx ConfigurationManager → "+PluginInfo.Name+" → 1. General → Enable HiZ culling.");
        }
        // On-screen notice; the log echo is debug-only. Failures use ReportFailure so they stay in the default log.
        internal void Report(string value){notice=value;Log.Debug(value);nextOverlay=0;}
        internal void ReportFailure(string value){notice=value;Log.Warning(value);nextOverlay=0;}
        internal void ReportBenchmarkProgress(string value,bool log){notice=value;if(log)Log.Debug(value);nextOverlay=0;}
        internal void Diagnostic(string value)=>Log.Debug(value);
        // Runs one feature's start. A failure logs one error and leaves only that feature off; the plugin keeps running.
        internal static bool TryStart(string feature,Action start)
        {
            try { start();return true; }
            catch(Exception error){Log.Error("Feature '"+feature+"' failed to start and is disabled: "+error);return false; }
        }
        void Update()
        {
            try
            {
                var current=Singleton<GameWorld>.Instantiated?Singleton<GameWorld>.Instance:null;
                bool dead=current!=null&&current.MainPlayer?.HealthController?.IsAlive==false;
                if(engine!=null&&!gate.TopologyValid)
                {
                    LogStartupPhaseRestart("map bake topology",PcGeometryGate.TopologyMutationSource,"GateTopology, ShadowTopology","active",0);
                    engine.RestoreAll();
                    do { DrainStartup(gate.PrepareTopology()); }while(!gate.TopologyValid);
                    DrainStartup(gate.SnapshotSteps());DrainStartup(gate.LightSteps());DrainStartup(gate.ReconcileSteps(false));
                    DrainStartup(engine.RefreshPcMembershipSteps());DrainStartup(engine.ShadowFinalizeSteps());
                }
                // Raid/world transitions, not absorbable topology mutations, own teardown.
                bool ended=!TryLiveRaid(out _,out var raidStatus)||(raidStatus!=GameStatus.Running&&raidStatus!=GameStatus.Started);
                if(current!=world||dead&&preparation!=null||ended&&(engine!=null||gate.IsOff||gate.HasCensusHandoffHistory)){InvalidateJitResolution();Reset("World/raid ended; vanilla until the next raid",false);gate.ClearCensusHandoffHistory();world=current;}
                if(engine!=null&&(!engine.Invalid||engine.CameraLayoutInvalid)&&TryPreparationCamera(out var gameplay)&&!engine.PreparedCameraMatches(gameplay))
                {
                    LogStartupPhaseRestart(engine.PreparedCameraObjectMatches(gameplay)?"gameplay camera layout":"gameplay camera replacement",
                        CoverageLifecycle.Describe(gameplay),"GPU","active",0);
                    DrainStartup(engine.RefreshPreparedCameraSteps(gameplay));
                    camera=gameplay;
                }
                if(engine!=null&&engine.Invalid){Log.Warning("Hi-Z invalidated: "+engine.Rejection);Reset("Validation failure; Hi-Z culling disabled. See log.",true);}
                ObserveStartup(current);
                engine?.SyncDepthMapping();
                if(engine?.TraceComplete==true)Report(engine.ExportTrace());
                AdvancePreparation();
                ProcessControls();
            }
            catch(Exception ex){Log.Error(ex);Reset("Failure: "+ex.Message+"; Hi-Z culling disabled",true);}
        }
        void LateUpdate(){if(benchmark!=null)benchmark.Sample(Mode,engine,DebugVisible,overlaySetting.Value);UpdateOverlay();}
        internal void SetMode(TestMode next)
        {
            // Never synchronously catch up a loading registry at the ownership switch.
            if(next==TestMode.D&&(preparation==null||!preparation.Complete))return;
            coveragePolicyChanged=false;
            hiZSetting.Value=next==TestMode.D;
            // Full teardown on transitions deliberately keeps camera readbacks and PC state
            // from crossing ownership generations; cold registration is separately reported.
            engine?.Dispose();engine=null;
            engineWorld=null;
            try
            {
                if(next==TestMode.A)
                {
                    if(preparation==null&&!double.IsNaN(startupActive)){LogStartupRestart("Hi-Z switched off");ClearStartupAttempt();}
                    CancelPreparation("Hi-Z switched off");gate.Restore();gate.ForgetTopology();Mode=next;
                    Report("Hi-Z culling off; vanilla Perfect Culling; "+gate.Status);LogConfigurationMenuState("Hi-Z culling off");return;
                }
                if(!ActivationReady)throw new InvalidOperationException("A live deployment countdown or started raid is required");
                world=Singleton<GameWorld>.Instance;TryPreparationCamera(out camera);engineWorld=world;
                // C owns the complete native pause/drain, reconciliation and commit Update.
                startupHandoffStart=Time.realtimeSinceStartupAsDouble;
                startupHandoffClock=System.Diagnostics.Stopwatch.GetTimestamp();
                startupHandoffLoading=Singleton<AbstractGame>.Instance.Status==GameStatus.Running;
                Log.Debug($"Hi-Z startup event: handoff start at {StartupOffset(startupHandoffStart)} s after Running ({(startupHandoffLoading?"loading":"raid")}, blocking)");
                preparation.BeginHandoff();
                FinishStartupHandoff();
            }
            catch
            {
                try { engine?.Dispose(); }
                finally { ReturnToVanilla(true,"handoff failed"); }
                throw;
            }
        }
        // Only failures clear the saved checkbox, so a broken state cannot retry every frame.
        void Reset(string message,bool disable)
        {
            try { engine?.Dispose(); }
            finally { ReturnToVanilla(disable,message); }
            if(disable)ReportFailure(message+"; "+gate.Status);
            else Report(message+"; "+gate.Status);
            benchmark?.AbortMatched(message);
        }
        void ReturnToVanilla(bool disable,string reason="return to vanilla / lifecycle reset")
        {
            engine=null;engineWorld=null;
            try
            {
                if(preparation==null&&(!double.IsNaN(startupPrepStart)||!double.IsNaN(startupActive)))LogStartupRestart(reason);
                CancelPreparation(reason);
            }
            finally
            {
                try { gate.Restore(); }
                finally
                {
                    try { gate.ForgetTopology();Mode=TestMode.A;if(disable)hiZSetting.Value=false; }
                    finally { ResetStartupTimeline(); }
                }
            }
        }
        static bool LocationScenePath(Scene scene)=>scene.path.Replace('\\','/').IndexOf("/Locations/",StringComparison.OrdinalIgnoreCase)>=0;
        void SceneUnloaded(Scene scene)
        {
            if(LocationScenePath(scene)){InvalidateJitResolution();Reset("Locations scene unloaded: "+scene.path,false);gate.ClearCensusHandoffHistory();}
        }
        void SceneLoaded(Scene scene,LoadSceneMode mode)
        {
            if(!LocationScenePath(scene))return;
            InvalidateJitResolution();
            Reset("Locations scene loaded: "+scene.path,false);
            gate.ClearCensusHandoffHistory();
            PcGeometryGate.TopologyChanged();
        }
        void OnDisable(){InvalidateJitResolution();ReleaseOverlay();benchmark?.Stop();Reset("Plugin disabled; vanilla Perfect Culling",false);}
        void OnDestroy()
        {
            if(shuttingDown)return;shuttingDown=true;ReleaseOverlay();
            InvalidateJitResolution();
            try { NativeCullingManager.Uninstall(); }
            catch(Exception error){Log.Warning("Native CullingManager unpatch failed: "+error.Message);}
            SceneManager.sceneUnloaded-=SceneUnloaded;SceneManager.sceneLoaded-=SceneLoaded;
            benchmark?.Stop();Reset("Plugin destroyed; vanilla Perfect Culling",false);
            if(bundle!=null)bundle.Unload(true);
        }
    }
}
