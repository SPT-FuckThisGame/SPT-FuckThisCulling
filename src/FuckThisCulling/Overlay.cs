using System;
using BepInEx.Configuration;
using UnityEngine;

namespace FuckThisCulling
{
    public sealed partial class Plugin
    {
        ConfigEntry<OverlayCorner> overlayCorner;
        ConfigEntry<float> overlayScale;
        OverlayHistory overlayHistory;
        OverlayPanel overlayPanel;
        VisibilityEngine overlaySource;
        TestMode overlayMode;
        bool overlayFailed;
        void UpdateOverlay()
        {
            if(!overlaySetting.Value){ReleaseOverlay();overlayFailed=false;return;}
            if(overlayFailed)return;
            var metrics=ActiveRuntimeMeasurement;long observeStart=metrics?.Begin()??0;
            try
            {
                if(overlayHistory==null)overlayHistory=new OverlayHistory();
                if(overlaySource!=engine||overlayMode!=Mode){overlayHistory.Reset();overlaySource=engine;overlayMode=Mode;nextOverlay=0;}
                double now=Time.realtimeSinceStartup;
                overlayHistory.Observe(now,Time.unscaledDeltaTime*1000.0,engine?.OverlayMetrics()??default(OverlayHistory.Input));
                if(metrics!=null){metrics.Elapsed(RuntimeMetrics.Counter.OverlayObserveMs,observeStart);metrics.Add(RuntimeMetrics.Counter.OverlayObserveCalls);}
                if(now<nextOverlay)return;nextOverlay=(float)(now+.25);
                long refreshStart=metrics?.Begin()??0;
                if(overlayPanel==null)overlayPanel=new OverlayPanel();
                bool frozen=engine?.Frozen==true;
                string mode=Mode==TestMode.A?"Vanilla PC":"Hi-Z culling";
                if(frozen)mode+=" · FROZEN";else if(DebugVisible)mode+=" · DEBUG VISIBLE";
                string detector=engine==null?"No Hi-Z queries":"GPU change mask · Every frame";
                string warning=engine?.TraceActive==true?"Renderer trace active — timings include recording work":"";
                if(benchmark?.Active==true&&warning.Length==0)warning="Frame CSV recording";
                overlayPanel.Refresh(overlayHistory,now,mode,detector+(engine!=null?KeepShadows.Value?" · Shadows kept":" · Shadows suppressed":""),warning,frozen);
                if(metrics!=null){metrics.Elapsed(RuntimeMetrics.Counter.OverlayRefreshMs,refreshStart);metrics.Add(RuntimeMetrics.Counter.OverlayRefreshCalls);}
            }
            catch(Exception error){FailOverlay(error);}
        }
        void FailOverlay(Exception error)
        {overlayFailed=true;ReleaseOverlay();Log.Error("History overlay disabled after UI error: "+error);}
        void ReleaseOverlay()
        {overlayPanel?.Dispose();overlayPanel=null;overlayHistory=null;overlaySource=null;nextOverlay=0;}
        void OnGUI()
        {
            benchmark?.DrawProgress();
            if(!overlaySetting.Value||overlayPanel==null||Event.current.type!=EventType.Repaint)return;
            var matrix=GUI.matrix;
            var metrics=ActiveRuntimeMeasurement;long repaintStart=metrics?.Begin()??0;
            try
            {
                var rect=OverlayPanel.Placement(Screen.width,Screen.height,overlayScale.Value,overlayCorner.Value,overlayPanel.Height);
                float scale=rect.width/OverlayPanel.Width;
                GUI.matrix=Matrix4x4.TRS(new Vector3(rect.x,rect.y,0),Quaternion.identity,new Vector3(scale,scale,1));
                overlayPanel.Draw();
            }
            catch(Exception error){FailOverlay(error);}
            finally{GUI.matrix=matrix;if(metrics!=null){metrics.Elapsed(RuntimeMetrics.Counter.OverlayRepaintMs,repaintStart);metrics.Add(RuntimeMetrics.Counter.OverlayRepaintCalls);}}
        }
    }
}
