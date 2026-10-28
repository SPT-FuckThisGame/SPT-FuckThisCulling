using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace FuckThisCulling
{
    public enum ShadowExperimentScope { All, OutsideCameraFrustumAtClick }
    internal sealed class ShadowExperiment
    {
        readonly Plugin host;
        readonly List<MeshRenderer> changed=new List<MeshRenderer>(110000);
        readonly List<GameObject> roots=new List<GameObject>();
        readonly List<MeshRenderer> renderers=new List<MeshRenderer>();
        readonly Plane[] planes=new Plane[6];
        internal int State { get; private set; } // CSV: 0 off, 1 All, 2 OutsideFrustum.
        internal bool Active=>State!=0;
        internal ShadowExperiment(Plugin plugin){host=plugin;}
        internal void Start(ShadowExperimentScope scope,Camera camera)
        {
            long start=Stopwatch.GetTimestamp();int examined=0;
            if(scope==ShadowExperimentScope.OutsideCameraFrustumAtClick)GeometryUtility.CalculateFrustumPlanes(camera,planes);
            State=scope==ShadowExperimentScope.All?1:2;
            try
            {
                for(int i=0;i<SceneManager.sceneCount;i++)
                {
                    var scene=SceneManager.GetSceneAt(i);
                    if(!VisibilityEngine.StartupPreparation.LocationScene(scene))continue;
                    roots.Clear();scene.GetRootGameObjects(roots);
                    foreach(var root in roots)
                    {
                        renderers.Clear();root.GetComponentsInChildren(true,renderers);
                        foreach(var renderer in renderers)
                        {
                            if(!PcGeometryGate.SceneObject(renderer))continue;
                            examined++;
                            if(renderer.shadowCastingMode!=ShadowCastingMode.ShadowsOnly||!renderer.enabled||!renderer.gameObject.activeInHierarchy||renderer.forceRenderingOff)continue;
                            if(scope==ShadowExperimentScope.OutsideCameraFrustumAtClick&&GeometryUtility.TestPlanesAABB(planes,renderer.bounds))continue;
                            changed.Add(renderer);renderer.forceRenderingOff=true;
                        }
                    }
                }
                host.Report($"Shadow experiment started: frame={Time.frameCount}, scope={scope}, examined={examined}, suppressed={changed.Count}, {Ms(start):F1} ms. Visual-breaking upper bound; stop to restore.");
            }
            catch{Stop("start failed");throw;}
            finally{roots.Clear();renderers.Clear();}
        }
        internal void Stop(string reason)
        {
            if(!Active)return;
            long start=Stopwatch.GetTimestamp();int restored=0,suppressed=changed.Count,state=State;State=0;
            foreach(var renderer in changed)
                if(renderer!=null&&renderer.forceRenderingOff){renderer.forceRenderingOff=false;restored++;}
            changed.Clear();
            host.Report($"Shadow experiment stopped: frame={Time.frameCount}, scope={(state==1?ShadowExperimentScope.All:ShadowExperimentScope.OutsideCameraFrustumAtClick)}, suppressed={suppressed}, restored={restored}, {Ms(start):F1} ms; {reason}.");
        }
        static double Ms(long start)=>(Stopwatch.GetTimestamp()-start)*(1000d/Stopwatch.Frequency);
    }
    public sealed partial class Plugin
    {
        ShadowExperiment shadowExperiment;
        internal int ShadowExperimentState=>shadowExperiment?.State??0;
        void ToggleShadowExperiment()
        {
            if(shadowExperiment.Active){shadowExperiment.Stop("Controls");return;}
            if(Mode!=TestMode.A||engine!=null||preparation!=null||hiZSetting.Value)
            {Report("Shadow experiment requires vanilla mode A, Hi-Z disabled and no preparation/handoff. Turn Enable HiZ culling off first.");return;}
            if(!RaidReady||!TryPreparationCamera(out var gameplay))
            {Report("Shadow experiment requires a started live raid and active FPS Camera.");return;}
            shadowExperiment.Start(ShadowScope.Value,gameplay);
        }
        bool BlockHiZDuringShadowExperiment()
        {
            if(shadowExperiment?.Active!=true)return false;
            if(hiZSetting.Value){hiZSetting.Value=false;Report("Hi-Z enable refused: stop the shadow experiment first (restores suppressed casters).");}
            return true;
        }
    }
}
