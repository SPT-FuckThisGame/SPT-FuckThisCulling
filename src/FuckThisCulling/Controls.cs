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
        enum ControlAction { None, Freeze, Csv, Trace, Census, MatchedBenchmark, ResolveJitAddresses }
        ConfigEntry<bool> hiZSetting;
        ConfigEntry<bool> debugSetting;
        bool previousDebug;
        bool coveragePolicyChanged;
        ControlAction pendingAction;
        void DrawActionMenu()
        {
            GUILayout.BeginVertical();
            if(GUILayout.Button(engine?.Frozen==true?"Resume Hi-Z evaluation":"Freeze current Hi-Z visibility"))pendingAction=ControlAction.Freeze;
            if(GUILayout.Button(benchmark?.Active==true?"Stop and save frame CSV":"Start frame CSV capture"))pendingAction=ControlAction.Csv;
            if(GUILayout.Button(benchmark?.MatchedActive==true?"Stop matched A/D benchmark":"Matched A/D benchmark"))pendingAction=ControlAction.MatchedBenchmark;
            if(GUILayout.Button(engine?.TraceActive==true?"Save renderer trace now":"Capture renderer churn (128 queries)"))pendingAction=ControlAction.Trace;
            if(GUILayout.Button("Export culling census"))pendingAction=ControlAction.Census;
            if(GUILayout.Button("Resolve JIT addresses (diagnostic)"))pendingAction=ControlAction.ResolveJitAddresses;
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
                case ControlAction.Csv:RunBenchmarkAction("Frame CSV capture",true);break;
                case ControlAction.MatchedBenchmark:RunBenchmarkAction("Matched benchmark",false);break;
                case ControlAction.Trace:Report(engine==null||engine.Frozen?"Renderer trace requires Hi-Z culling enabled and unfrozen":engine.TraceActive?engine.ExportTrace():engine.StartTrace("churn-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"),128));break;
                case ControlAction.Census:
                    if(engine!=null)Report(engine.ExportCullingCensus());
                    else Report(TryPreparationCamera(out var censusCamera)?VisibilityEngine.ExportCullingCensus(this,gate,censusCamera):"Culling census needs an active FPS camera");
                    break;
                case ControlAction.ResolveJitAddresses:jitResolveRequested=true;break;
            }
            AdvanceJitAddressResolution();
        }
        // A benchmark failure (capture I/O and the like) must not escalate to Update's catch, which would disable Hi-Z.
        void RunBenchmarkAction(string what,bool plain)
        {
            if(benchmark==null)return;
            try { if(plain)benchmark.Toggle();else benchmark.ToggleMatched(); }
            catch(Exception error)
            {
                Log.Error(what+" failed: "+error);
                Report(what+" failed: "+error.Message);
            }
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
            if(!Log.DebugEnabled)return;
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
                    Log.Debug("ConfigurationManager ["+trigger+"]: enabled="+menu.enabled+", active="+menu.gameObject.activeInHierarchy+", displaying="+displaying+", overrideHotkey="+overrideHotkey+", cursor="+Cursor.lockState+"/"+Cursor.visible);
                    return;
                }
                Log.Debug("ConfigurationManager ["+trigger+"]: no loaded manager instance");
            }
            catch(Exception error){Log.Debug("ConfigurationManager diagnostic: "+error.Message);}
        }
    }
}
