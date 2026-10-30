using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace FuckThisCulling
{
    internal sealed partial class PcGeometryGate
    {
        private struct LightSource
        {
            internal PerfectCullingCrossSceneGroup Component;
            internal PerfectCullingBakeGroup Group;
            internal object SyncRoot;
        }
        private sealed class FollowedLight
        {
            internal bool ExpectedVisible,Owned=true,DrainOwned;
            internal readonly List<LightSource> Sources=new List<LightSource>();
        }
        private readonly Dictionary<CullingObject,FollowedLight> lightSources=new Dictionary<CullingObject,FollowedLight>();
        // History survives topology rebuilds and fail-open, for exact, ownership-aware restoration.
        private readonly Dictionary<CullingObject,FollowedLight> lightHistory=new Dictionary<CullingObject,FollowedLight>();
        private readonly List<CullingObject> lightOrder=new List<CullingObject>();
        private Func<PerfectCullingCrossSceneGroup,int> lightGroupCounter;
        private LightRefreshCursor lightRefresh;
        private long lightGeneration=-1,lightRefreshPasses,lightEnables,lightDisables,lightRelinquished;
        private int lightFollowed;
        private bool lightStopped;
        private string lightFailure;
        private double lightNotReadySince=double.NaN;
        private Vector3 lightObserverPosition;
        private const int LightStepsPerFrame=512;
        private const double LightReadinessTimeout=5d;
        private string LightStatus=>$"; lights followed {lightFollowed}, light passes={lightRefreshPasses}, enables={lightEnables}, disables={lightDisables}, relinquished={lightRelinquished}, light fail-open={lightFailure??"none"}";

        private void PrepareLightEligibility(PerfectCullingCrossSceneGroup[] components,Layout layout,Snapshot saved)
        {
            lightSources.Clear();lightOrder.Clear();lightRefresh=null;lightFollowed=0;
            lightStopped=false;lightGeneration=-1;lightNotReadySince=double.NaN;
            try
            {
                // Compile at handoff; reflection would box every component counter read.
                var parameter=Expression.Parameter(typeof(PerfectCullingCrossSceneGroup),"component");
                lightGroupCounter=Expression.Lambda<Func<PerfectCullingCrossSceneGroup,int>>(
                    Expression.Field(parameter,layout.GroupCounter),parameter).Compile();
                foreach(var component in components??Array.Empty<PerfectCullingCrossSceneGroup>())
                {
                    if(!SceneObject(component))continue;
                    object syncRoot=layout.VisibilityLock.GetValue(component);
                    foreach(var group in component.bakeGroups??Array.Empty<PerfectCullingBakeGroup>())
                    {
                        if(group==null)continue;
                        foreach(var light in group.cullingLightObjects??Array.Empty<CullingObject>())
                        {
                            if(!(light is CullingLightObject||light is CullingAdvancedLightObject)||!SceneObject(light))continue;
                            if(!saved.LightAutocull.ContainsKey(light))saved.LightAutocull.Add(light,light.IsAutocullVisible);
                            if(!lightSources.TryGetValue(light,out var state))
                            {
                                if(!lightHistory.TryGetValue(light,out state))
                                {
                                    state=new FollowedLight{ExpectedVisible=light.IsAutocullVisible};
                                    lightHistory.Add(light,state);
                                }
                                else
                                {
                                    ValidateLightOwnership(light,state,saved);
                                    state.Sources.Clear();
                                }
                                lightSources.Add(light,state);lightOrder.Add(light);
                                if(state.Owned)lightFollowed++;
                            }
                            state.Sources.Add(new LightSource{Component=component,Group=group,SyncRoot=syncRoot});
                        }
                    }
                }
                lightRefresh=new LightRefreshCursor(this);
            }
            catch(Exception error){FailOpenLights("membership capture: "+error.GetType().Name+": "+error.Message);}
        }

        private bool ValidateLightOwnership(CullingObject light,FollowedLight state,Snapshot saved)
        {
            if(!state.Owned)return false;
            if(light!=null&&light.IsAutocullVisible==state.ExpectedVisible)return true;
            state.Owned=false;lightRelinquished++;
            if(!lightStopped&&lightFollowed>0&&lightSources.ContainsKey(light))lightFollowed--;
            if(saved!=null&&saved.WrittenLights.Remove(light))state.DrainOwned=true;
            return false;
        }

        private void ApplyLightEligibility(CullingObject light,bool visible)
        {
            if(!lightSources.TryGetValue(light,out var state)||!ValidateLightOwnership(light,state,snapshot))return;
            if(light.IsAutocullVisible==visible)return;
            snapshot.WrittenLights.Add(light);
            state.ExpectedVisible=visible;
            // Keep the native continuation scheduled: distance/frustum/fade and component budgets
            // remain native policy. Only handoff, fail-open and exit drain displaced workers.
            light.SetAutocullVisibility(visible);
            if(visible)lightEnables++;else lightDisables++;
        }

        private bool TryLightSourceVisible(LightSource source,out bool visible)
        {
            if(!SceneObject(source.Component)||source.Group==null||source.SyncRoot==null)
                throw new InvalidOperationException("light bake membership lost");
            lock(source.SyncRoot)
            {
                int counter=lightGroupCounter(source.Component);
                if(source.Component.AllowAdaptiveGridMapping&&!PcDynamicGridPassthrough.GroupDecoded(source.Component,counter))
                {visible=false;return false;}
                visible=source.Group.updateCounter==counter;
                return true;
            }
        }

        // Each step visits one captured membership (or retires one dead/relinquished light).
        // Native PC writes last-writer-wins; OR across all groups is deliberately conservative.
        private sealed class LightRefreshCursor : IEnumerator
        {
            private readonly PcGeometryGate gate;
            private int index,sourceIndex;
            private bool visible;
            private long readGeneration=-1;
            internal bool Running,Interrupted;
            internal LightRefreshCursor(PcGeometryGate gate){this.gate=gate;}
            public object Current=>null;
            public void Reset(){index=sourceIndex=0;visible=false;readGeneration=-1;Running=true;Interrupted=false;}
            internal void Abort()
            {
                index=sourceIndex=0;visible=false;readGeneration=-1;Running=false;Interrupted=true;
                gate.lightGeneration=-1;
            }
            internal void ObserveGeneration(long generation)
            {
                if(generation==readGeneration)return;
                readGeneration=generation;index=sourceIndex=0;visible=false;
                gate.lightGeneration=generation;
            }
            public bool MoveNext()
            {
                if(index>=gate.lightOrder.Count){Running=false;return false;}
                var light=gate.lightOrder[index];
                if(light==null||!gate.lightSources.TryGetValue(light,out var state)||!state.Owned)
                {index++;sourceIndex=0;visible=false;return true;}
                if(sourceIndex<state.Sources.Count)
                {
                    if(!gate.TryLightSourceVisible(state.Sources[sourceIndex],out bool sourceVisible))
                    {Abort();return false;}
                    visible|=sourceVisible;sourceIndex++;
                }
                if(sourceIndex==state.Sources.Count)
                {
                    // A worker may complete a replacement decode between membership reads.
                    if(gate.decodeCamera!=null)
                    {
                        bool ready=PcDynamicGridPassthrough.DesiredReady(gate.lightObserverPosition,out long current,out _,out _);
                        if(!ready||current!=readGeneration){Abort();return false;}
                    }
                    gate.ApplyLightEligibility(light,visible);
                    index++;sourceIndex=0;visible=false;
                }
                return true;
            }
        }

        internal void CheckLightCamera(Camera camera)
        {
            if(!lightStopped&&lightFollowed>0&&(camera==null||!ReferenceEquals(camera,decodeCamera)))
                FailOpenLights("gameplay camera observer lost or replaced");
        }
        internal void UpdateLightEligibility(double now)
        {
            if(snapshot==null||lightStopped||lightFollowed==0)return;
            try
            {
                if(decodeCamera==null){FailOpenLights("gameplay camera lost");return;}
                if(!TopologyValid){FailOpenLights("PC topology changed");return;}
                lightObserverPosition=decodeCamera.transform.position;
                if(!PcDynamicGridPassthrough.DesiredReady(lightObserverPosition,out long generation,out _,out string reason))
                {lightRefresh?.Abort();LightReadinessLost(now,reason);return;}
                if(lightRefresh==null)return;
                if(!lightRefresh.Running)
                {
                    if(generation==lightGeneration)return;
                    lightGeneration=generation;lightRefresh.Reset();
                }
                lightRefresh.ObserveGeneration(generation);
                // One budget only; no catch-up work after a hitch or skipped generations.
                for(int step=0;step<LightStepsPerFrame;step++)
                    if(!lightRefresh.MoveNext())
                    {
                        if(lightRefresh.Interrupted)
                        {
                            PcDynamicGridPassthrough.DesiredReady(lightObserverPosition,out _,out _,out string interruptedReason);
                            LightReadinessLost(now,interruptedReason);return;
                        }
                        lightRefreshPasses++;break;
                    }
                lightNotReadySince=double.NaN;
            }
            catch(Exception error){FailOpenLights(error.GetType().Name+": "+error.Message);}
        }
        private void LightReadinessLost(double now,string reason)
        {
            if(double.IsNaN(lightNotReadySince))lightNotReadySince=now;
            if((reason!=null&&reason.IndexOf("failed",StringComparison.OrdinalIgnoreCase)>=0)||now-lightNotReadySince>=LightReadinessTimeout)
                FailOpenLights(reason??"desired decode readiness timed out");
        }
        private void FailOpenLights(string reason)
        {
            if(lightStopped)return;
            lightStopped=true;lightFailure=reason;
            if(lightRefresh!=null)lightRefresh.Running=false;
            foreach(var light in lightOrder)
            {
                if(light==null||!lightSources.TryGetValue(light,out var state))continue;
                try
                {
                    if(!ValidateLightOwnership(light,state,snapshot))continue;
                    snapshot.WrittenLights.Add(light);state.ExpectedVisible=true;
                    SettleLightAutocull(light,true);
                }
                catch(Exception) { /* Preserve the journal so Restore can retry the native baseline. */ }
            }
            lightFollowed=0;
            try{RetainedLog?.Invoke("PC light eligibility failed open: "+reason+"; followed lights released, following stopped");}
            catch(Exception) { }
        }
        private bool CanRestoreLight(CullingObject light,Snapshot saved)
        {
            return !lightHistory.TryGetValue(light,out var state)||ValidateLightOwnership(light,state,saved);
        }
        private bool NeedsLightDrain(CullingObject light,Snapshot saved)
        {
            return saved.WrittenLights.Contains(light)||
                lightHistory.TryGetValue(light,out var state)&&state.DrainOwned;
        }
        private void ResetLightEligibility()
        {
            ClearLightEligibility();
            lightRefreshPasses=lightEnables=lightDisables=lightRelinquished=0;lightFailure=null;
        }
        private void ClearLightEligibility()
        {
            lightSources.Clear();lightHistory.Clear();lightOrder.Clear();lightRefresh=null;lightGroupCounter=null;
            lightStopped=false;lightGeneration=-1;lightFollowed=0;lightNotReadySince=double.NaN;
        }
    }
}
