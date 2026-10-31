using System;
using BepInEx.Configuration;
using UnityEngine;

namespace FuckThisCulling
{
    public sealed partial class Plugin
    {
        // ConfigurationManager consumes tag fields by name. No dependency on its
        // assembly: the plugin and overlay still work if that menu is absent.
        sealed class ConfigurationManagerAttributes
        {
            public Action<ConfigEntryBase> CustomDrawer;
            public bool HideDefaultButton,HideSettingName;
            public string Category,DispName,Description;
            public bool? IsAdvanced;
            public int Order;
        }
        enum ControlAction { None, Freeze, Csv, Trace, Census, ShadowExperiment, MatchedBenchmark, ResolveJitAddresses }
        ConfigEntry<bool> hiZSetting;
        ConfigEntry<bool> debugSetting;
        bool previousDebug;
        bool coveragePolicyChanged;
        ControlAction pendingAction;
        void BindControls()
        {
            hiZSetting=Config.Bind("Controls","EnableHiZCulling",true,SettingDescription(CullingCategory,"Enable HiZ culling",100,"Replace Perfect Culling geometry visibility with Hi-Z culling; this choice is saved and starts automatically once a raid has started. Ending the raid returns to vanilla visibility, and a runtime failure turns this setting off."));
            Config.Bind("Controls","Status","",SettingDescription(CullingCategory,"Status",90,"Current Hi-Z state, depth mapping and latest action result. Check here when culling is waiting to start or an action fails.",drawer:_=>GUILayout.Label("Hi-Z culling: "+(SuppressionMode?"on":hiZSetting.Value?"enabled; waiting for a started raid":"off")+"\nDepth Y: "+(FlipDepthY.Value?"flipped (test)":"original")+"\n"+notice)));
            Config.Bind("Controls","Actions","",SettingDescription(CullingCategory,"Actions",80,"Freeze or resume visibility, record frame timings, capture renderer changes, export a culling census or resolve captured JIT addresses. Buttons run once on the next game update; diagnostics add measurement overhead.",drawer:_=>DrawActionMenu()));
            ShadowScope=Config.Bind("Controls","ShadowExperimentScope",ShadowExperimentScope.OutsideCameraFrustumAtClick,SettingDescription(CullingCategory,"Shadow experiment scope",75,"All suppresses every eligible ShadowsOnly caster; OutsideCameraFrustumAtClick snapshots only casters fully outside the FPS Camera frustum at the click. Scope changes apply on the next start. Visual-breaking upper-bound probe, vanilla mode A only."));
        }
        void DrawActionMenu()
        {
            GUILayout.BeginVertical();
            if(GUILayout.Button(engine?.Frozen==true?"Resume Hi-Z evaluation":"Freeze current Hi-Z visibility"))pendingAction=ControlAction.Freeze;
            if(GUILayout.Button(benchmark.Active?"Stop and save frame CSV":"Start frame CSV capture"))pendingAction=ControlAction.Csv;
            if(GUILayout.Button(benchmark.MatchedActive?"Stop matched A/D benchmark":"Matched A/D benchmark"))pendingAction=ControlAction.MatchedBenchmark;
            if(GUILayout.Button(engine?.TraceActive==true?"Save renderer trace now":"Capture renderer churn (128 queries)"))pendingAction=ControlAction.Trace;
            if(GUILayout.Button("Export culling census"))pendingAction=ControlAction.Census;
            if(GUILayout.Button("Resolve JIT addresses (diagnostic)"))pendingAction=ControlAction.ResolveJitAddresses;
            if(GUILayout.Button(shadowExperiment?.Active==true?"Stop shadow experiment and restore casters":"Shadow experiment: suppress ShadowsOnly casters"))pendingAction=ControlAction.ShadowExperiment;
            GUILayout.EndVertical();
        }
        void SetDebugVisible(bool value)
        {
            debugSetting.Value=value;
            if(previousDebug==value)return;
            previousDebug=value;engine?.RestoreAll();
            Report(value?"Visibility debug ON: queries active; research suppression bypassed":"Visibility debug OFF: research suppression active");
        }
        void ProcessControls()
        {
            // Config drawers run inside ConfigurationManager's layout traversal.
            // Keep persistence and mode teardown out of OnGUI.
            if(previousDebug!=DebugVisible)SetDebugVisible(DebugVisible);
            if(coveragePolicyChanged)
            {
                coveragePolicyChanged=false;
                // Hook-covered entries are intentionally not polled. Rebuild
                // their cached eligibility once after a family setting changes.
                if(SuppressionMode)Reset("Hi-Z policy changed; preparing replacement with vanilla Perfect Culling",false);
                else if(preparation!=null)CancelPreparation("Hi-Z policy changed; preparing replacement");
            }
            // Countdown is an activation-only gate. Once committed, same-world
            // Running/Started liveness does not depend on the UI screen.
            if(!hiZSetting.Value){CancelPreparation("Hi-Z disabled");if(Mode!=TestMode.A)SetMode(TestMode.A);}
            else if(Mode!=TestMode.D&&preparation?.Complete==true&&ActivationReady)SetMode(TestMode.D);
            var action=pendingAction;pendingAction=ControlAction.None;
            switch(action)
            {
                case ControlAction.Freeze:Report(engine==null?"Freeze requires Hi-Z culling enabled":DebugVisible?"Turn off KeepAllResearchGeometryVisible before freezing suppression":engine.ToggleFreeze());break;
                case ControlAction.Csv:benchmark.Toggle();break;
                case ControlAction.MatchedBenchmark:benchmark.ToggleMatched();break;
                case ControlAction.Trace:Report(engine==null||engine.Frozen?"Renderer trace requires Hi-Z culling enabled and unfrozen":engine.TraceActive?engine.ExportTrace():engine.StartTrace("churn-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"),128));break;
                case ControlAction.Census:
                    if(engine!=null)Report(engine.ExportCullingCensus());
                    else Report(TryPreparationCamera(out var censusCamera)?VisibilityEngine.ExportCullingCensus(this,gate,censusCamera):"Culling census needs an active FPS camera");
                    break;
                case ControlAction.ShadowExperiment:ToggleShadowExperiment();break;
                case ControlAction.ResolveJitAddresses:jitResolveRequested=true;break;
            }
            AdvanceJitAddressResolution();
        }
        // The matched driver changes the saved checkbox, leaving preparation,
        // handoff and restoration on the exact same path as the normal toggle.
        internal bool BenchmarkRequestedHiZ=>hiZSetting.Value;
        internal void RequestBenchmarkMode(bool enabled){hiZSetting.Value=enabled;}
        internal bool BenchmarkModeActive(TestMode target)=>Mode==target&&(target==TestMode.A?engine==null:SuppressionMode&&engine!=null&&!engine.Invalid);
        Func<bool> benchmarkMenuOpen;
        bool benchmarkMenuResolved;
        internal bool BenchmarkUiOpen
        {
            get
            {
                if(!benchmarkMenuResolved)
                {
                    benchmarkMenuResolved=true;
                    foreach(var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                    {
                        var menu=info.Instance;
                        if(menu==null||menu.GetType().FullName!="ConfigurationManager.ConfigurationManager")continue;
                        var getter=menu.GetType().GetProperty("DisplayingWindow")?.GetGetMethod();
                        if(getter!=null&&getter.ReturnType==typeof(bool))benchmarkMenuOpen=(Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),menu,getter);
                        break;
                    }
                }
                return benchmarkMenuOpen!=null&&benchmarkMenuOpen();
            }
        }
        void LogConfigurationMenuState(string trigger)
        {
            // Optional, on-demand diagnostics only. This does not take ownership of
            // the menu's hotkey, cursor, enabled state or window state.
            try
            {
                foreach(var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                {
                    var menu=info.Instance;
                    if(menu==null||menu.GetType().FullName!="ConfigurationManager.ConfigurationManager")continue;
                    var type=menu.GetType();
                    var displaying=type.GetProperty("DisplayingWindow")?.GetValue(menu,null);
                    var overrideHotkey=type.GetField("OverrideHotkey")?.GetValue(menu);
                    Logger.LogInfo("ConfigurationManager ["+trigger+"]: enabled="+menu.enabled+", active="+menu.gameObject.activeInHierarchy+", displaying="+displaying+", overrideHotkey="+overrideHotkey+", cursor="+Cursor.lockState+"/"+Cursor.visible);
                    return;
                }
                Logger.LogInfo("ConfigurationManager ["+trigger+"]: no loaded manager instance");
            }
            catch(Exception error){Logger.LogWarning("ConfigurationManager diagnostic: "+error.Message);}
        }
    }
}
