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
        // Membership is captured once at handoff, through the same traversal as the seed.
        // Runtime refresh visits only retained memberships; it never scans the registry/topology.
        private struct RetainedSource
        {
            internal PerfectCullingCrossSceneGroup Component;
            internal PerfectCullingBakeGroup Group;
            internal ScreenDistanceSwitcher Switcher;
            internal AutocullLODGroupCell Cell;
            internal object SyncRoot;
        }
        private sealed class RetainedDetail
        {
            internal Flags Baseline;
            internal bool Transferred;
            internal bool ExpectedEnabled,ExpectedForced,OwnEnabled=true,OwnForced=true;
            internal readonly List<RetainedSource> Sources=new List<RetainedSource>();
        }
        private readonly Dictionary<Renderer,RetainedDetail> retainedDetails=new Dictionary<Renderer,RetainedDetail>();
        // Keep restoration provenance after fail-open, relinquishment and engine transfer.
        private readonly Dictionary<Renderer,RetainedDetail> retainedHistory=new Dictionary<Renderer,RetainedDetail>();
        private readonly List<Renderer> retainedOrder=new List<Renderer>();
        private readonly List<Renderer> retainedMutationRenderers=new List<Renderer>();
        private bool buildingRetainedSources,retainedStopped;
        private RetainedRefreshCursor retainedRefresh;
        private long retainedGeneration=-1,retainedRefreshPasses,retainedReveals,retainedRehides,retainedVetoOnlyReveals;
        private Func<PerfectCullingCrossSceneGroup,int> retainedGroupCounter;
        private double retainedNotReadySince=double.NaN;
        private Vector3 retainedObserverPosition;
        private string retainedFailure;
        internal Action<string> RetainedLog;
        private const int RetainedStepsPerFrame=64;
        private const double RetainedReadinessTimeout=5d;
        private string RetainedStatus=>$"; retained={retainedDetails.Count}, retained passes={retainedRefreshPasses}, reveals={retainedReveals}, re-hides={retainedRehides}, veto-only revealed {retainedVetoOnlyReveals}, fail-open={retainedFailure??"none"}";

        private void RetainDetail(Renderer renderer)
        {
            if(retainedStopped||retainedDetails.ContainsKey(renderer))return;
            if(snapshot==null||!snapshot.Renderers.TryGetValue(renderer,out var baseline))
                throw new InvalidOperationException("Retained PC detail has no captured baseline");
            // Mirror the seed: applied-hidden baselines are restored verbatim; a desired-only (visible baseline) seed is
            // enabled=false/unforced for CanDisable details and force-off/enabled otherwise.
            bool desiredOnly=baseline.Enabled&&!baseline.Forced,viaEnabled=desiredOnly&&CanDisable(renderer);
            var state=new RetainedDetail{Baseline=baseline,ExpectedEnabled=baseline.Enabled&&!viaEnabled,
                ExpectedForced=desiredOnly?!viaEnabled:baseline.Forced};
            retainedDetails.Add(renderer,state);retainedHistory[renderer]=state;retainedOrder.Add(renderer);
            RecordHandoffOutcome(renderer,"retained");
            ValidateRetainedOwnership(renderer,state);
        }

        private void PrepareRetainedSources()
        {
            if(retainedDetails.Count==0||retainedStopped)return;
            try
            {
                // Compile once at the ownership boundary: reflection would box an Int32 per source step.
                var component=Expression.Parameter(typeof(PerfectCullingCrossSceneGroup),"component");
                retainedGroupCounter=Expression.Lambda<Func<PerfectCullingCrossSceneGroup,int>>(
                    Expression.Field(component,preparedLayout.GroupCounter),component).Compile();
                foreach(var state in retainedDetails.Values)state.Sources.Clear();
                buildingRetainedSources=true;
                CaptureDesiredVisibility(preparedComponents,preparedSwitchers,preparedLayout);
                if(!useDesiredSeed){FailOpenRetained(seedFallback);return;}
                foreach(var state in retainedDetails.Values)
                {
                    // Static switcher/cell writers are suppressed in D; their handoff vetoes cannot
                    // supply live visibility. Preserve all-source AND only for the initial seed.
                    state.Sources.RemoveAll(source=>ReferenceEquals(source.Component,null));
                    for(int i=0;i<state.Sources.Count;i++)
                    {
                        var source=state.Sources[i];
                        source.SyncRoot=preparedLayout.VisibilityLock.GetValue(source.Component);
                        state.Sources[i]=source;
                    }
                }
                ReleaseVetoOnlyRetained();
                retainedRefresh=new RetainedRefreshCursor(this);
                // Also correct stale applied-hidden flags on the first paced pass.
                retainedGeneration=-1;
            }
            catch(Exception error){FailOpenRetained("membership capture: "+error.GetType().Name+": "+error.Message);}
            finally{buildingRetainedSources=false;}
        }

        private void ReleaseVetoOnlyRetained()
        {
            foreach(var renderer in retainedOrder)
            {
                if(renderer==null||!retainedDetails.TryGetValue(renderer,out var state)||state.Sources.Count!=0)continue;
                if(ValidateRetainedOwnership(renderer,state)){RevealRetained(renderer,state);retainedVetoOnlyReveals++;RecordHandoffOutcome(renderer,"veto-only-revealed");}
                retainedDetails.Remove(renderer);
            }
        }

        private bool ValidateRetainedOwnership(Renderer renderer,RetainedDetail state)
        {
            if(renderer==null){retainedDetails.Remove(renderer);return false;}
            bool changed=false;
            if(state.OwnEnabled&&renderer.enabled!=state.ExpectedEnabled){state.OwnEnabled=false;changed=true;}
            if(state.OwnForced&&renderer.forceRenderingOff!=state.ExpectedForced){state.OwnForced=false;changed=true;}
            if(!changed)return true;
            // Relinquish the changed property, and release only the other flag still ours.
            RevealRetained(renderer,state);
            RecordHandoffOutcome(renderer,"released");
            retainedDetails.Remove(renderer);
            return false;
        }

        private void RevealRetained(Renderer renderer,RetainedDetail state)
        {
            bool hidden=!renderer.enabled||renderer.forceRenderingOff;
            if(state.OwnForced&&renderer.forceRenderingOff){renderer.forceRenderingOff=false;state.ExpectedForced=false;}
            if(state.OwnEnabled&&!renderer.enabled){renderer.enabled=true;state.ExpectedEnabled=true;}
            if(hidden&&renderer.enabled&&!renderer.forceRenderingOff)retainedReveals++;
        }

        private void ApplyRetainedVisibility(Renderer renderer,bool visible)
        {
            if(!retainedDetails.TryGetValue(renderer,out var state)||!ValidateRetainedOwnership(renderer,state))return;
            if(visible){RevealRetained(renderer,state);return;}
            // PC detail MeshRenderers hide through enabled=false exactly like PC's own PerfectCullingBakeGroup.Toggle; Unity LOD
            // selection is unaffected (the original "never write enabled" concern covered LODGroup.enabled, not renderers).
            // Renderers with other enabled writers (CanDisable=false) keep forceRenderingOff. Already-hidden renderers are untouched.
            if(!renderer.enabled||renderer.forceRenderingOff)return;
            if(state.OwnEnabled&&CanDisable(renderer))
            {renderer.enabled=false;state.ExpectedEnabled=false;retainedRehides++;}
            else if(state.OwnForced)
            {renderer.forceRenderingOff=true;state.ExpectedForced=true;retainedRehides++;}
        }

        internal bool HasRetainedHidden(Renderer renderer)
        {
            return renderer!=null&&retainedDetails.TryGetValue(renderer,out var state)&&
                ValidateRetainedOwnership(renderer,state)&&(!renderer.enabled||renderer.forceRenderingOff);
        }
        internal bool ClaimRetainedHidden(Renderer renderer)
        {
            if(!HasRetainedHidden(renderer))return false;
            var state=retainedDetails[renderer];
            // Startup ownership restores to visible before the gate's native baseline restore.
            // After transfer only the engine writes; our history is used exclusively on exit.
            state.ExpectedEnabled=true;state.ExpectedForced=false;
            state.Transferred=true;
            retainedDetails.Remove(renderer);
            RecordHandoffOutcome(renderer,"claimed");
            return true;
        }
        internal void ReleaseRetainedVisible(Renderer renderer)
        {
            if(renderer!=null&&retainedDetails.TryGetValue(renderer,out var state)&&ValidateRetainedOwnership(renderer,state)&&renderer.enabled&&!renderer.forceRenderingOff)
            {state.Transferred=true;retainedDetails.Remove(renderer);RecordHandoffOutcome(renderer,"released");}
        }

        internal void RelinquishRetainedStartupFlags(Renderer renderer,bool enabled,bool forced)
        {
            if(renderer==null||!retainedHistory.TryGetValue(renderer,out var state)||!state.Transferred)return;
            if(enabled)state.OwnEnabled=false;
            if(forced)state.OwnForced=false;
        }

        internal void ReleaseRetainedForMutation(Renderer renderer)
        {
            RecordHandoffOutcome(renderer,"released");
            if(renderer==null||!retainedHistory.TryGetValue(renderer,out var state))return;
            if(!state.Transferred&&ValidateRetainedOwnership(renderer,state))RevealRetained(renderer,state);
            retainedDetails.Remove(renderer);
            // The native lifecycle is now authoritative, including future exit flags.
            // Keeping the old PC baseline would re-hide picked-up/player-owned geometry.
            state.Transferred=true;state.OwnEnabled=state.OwnForced=false;
        }

        internal void ReleaseRetainedOwner(Component owner)
        {
            if(owner==null||retainedHistory.Count==0)return;
            // Include omitted/unregistered descendants, not just engine registry entries.
            // This is an affected-owner mutation walk, never a per-frame retained/registry scan.
            try
            {
                owner.GetComponentsInChildren<Renderer>(true,retainedMutationRenderers);
                foreach(var renderer in retainedMutationRenderers)ReleaseRetainedForMutation(renderer);
            }
            finally{retainedMutationRenderers.Clear();}
        }

        private bool RevealRetainedHistory(Renderer renderer)
        {
            if(!retainedHistory.TryGetValue(renderer,out var state))return false;
            if(ValidateRetainedOwnership(renderer,state))RevealRetained(renderer,state);
            return true;
        }

        private bool TryRetainedSourceVisible(RetainedSource source,out bool visible)
        {
            if(!SceneObject(source.Component)||source.Group==null||source.SyncRoot==null)
                throw new InvalidOperationException("retained bake membership lost");
            lock(source.SyncRoot)
            {
                int counter=retainedGroupCounter(source.Component);
                // DecodePrefix invalidates GroupDecoded before callbacks update the live counters.
                // A replacement decode is transient, not a lost-membership/ownership error.
                if(source.Component.AllowAdaptiveGridMapping&&!PcDynamicGridPassthrough.GroupDecoded(source.Component,counter))
                {visible=false;return false;}
                visible=source.Group.updateCounter==counter;
                return true;
            }
        }

        // One reusable cursor; claims remove dictionary entries without invalidating this stable list.
        // Each step reads one source (or retires one empty/dead detail). The last AND source
        // applies its reveal in the SAME step, never through a budgeted reveal queue.
        private sealed class RetainedRefreshCursor : IEnumerator
        {
            readonly PcGeometryGate gate;
            int index,sourceIndex;
            long readGeneration=-1;
            bool visible=true;
            internal bool Running;
            internal bool Interrupted;
            internal RetainedRefreshCursor(PcGeometryGate gate){this.gate=gate;}
            public object Current=>null;
            public void Reset(){index=sourceIndex=0;visible=true;Running=true;Interrupted=false;readGeneration=-1;}
            internal void Abort()
            {
                index=sourceIndex=0;visible=true;readGeneration=-1;Running=false;Interrupted=true;
                gate.retainedGeneration=-1;
            }
            internal void ObserveGeneration(long generation)
            {
                if(generation==readGeneration)return;
                readGeneration=generation;index=sourceIndex=0;visible=true;
            }
            public bool MoveNext()
            {
                if(index>=gate.retainedOrder.Count){Running=false;return false;}
                var renderer=gate.retainedOrder[index];
                if(renderer==null||!gate.retainedDetails.TryGetValue(renderer,out var state))
                {gate.retainedDetails.Remove(renderer);index++;sourceIndex=0;visible=true;return true;}
                if(sourceIndex<state.Sources.Count)
                {
                    if(!gate.TryRetainedSourceVisible(state.Sources[sourceIndex],out bool sourceVisible))
                    {Abort();return false;}
                    visible&=sourceVisible;sourceIndex++;
                }
                if(sourceIndex==state.Sources.Count)
                {
                    // A decoder can finish between source reads (including on a worker).
                    // Never combine different generations into a supposedly visible AND.
                    if(gate.decodeCamera!=null)
                    {
                        bool ready=PcDynamicGridPassthrough.DesiredReady(gate.retainedObserverPosition,out long current,out _,out _);
                        if(!ready||current!=readGeneration)
                        {Abort();return false;}
                    }
                    gate.ApplyRetainedVisibility(renderer,visible);
                    index++;sourceIndex=0;visible=true;
                }
                return true;
            }
        }

        internal void CheckRetainedCamera(Camera camera)
        {
            if(retainedDetails.Count>0&&(camera==null||!ReferenceEquals(camera,decodeCamera)))
                FailOpenRetained("gameplay camera observer lost or replaced");
        }

        internal void UpdateRetainedDetails(double now)
        {
            if(snapshot==null||retainedStopped||retainedDetails.Count==0)return;
            try
            {
                if(decodeCamera==null){FailOpenRetained("gameplay camera lost");return;}
                if(!TopologyValid){FailOpenRetained("PC topology changed");return;}
                retainedObserverPosition=decodeCamera.transform.position;
                if(!PcDynamicGridPassthrough.DesiredReady(retainedObserverPosition,out long generation,out _,out string reason))
                {
                    retainedRefresh?.Abort();
                    RetainedReadinessLost(now,reason);
                    return;
                }
                if(retainedRefresh==null)return;
                if(!retainedRefresh.Running)
                {
                    if(generation==retainedGeneration)return;
                    retainedGeneration=generation;retainedRefresh.Reset();
                }
                retainedRefresh.ObserveGeneration(generation);
                // Exactly one fixed budget, even after a hitch or several completed generations.
                for(int step=0;step<RetainedStepsPerFrame;step++)
                    if(!retainedRefresh.MoveNext())
                    {
                        if(retainedRefresh.Interrupted)
                        {
                            PcDynamicGridPassthrough.DesiredReady(retainedObserverPosition,out _,out _,out string interruptedReason);
                            RetainedReadinessLost(now,interruptedReason);
                            return;
                        }
                        retainedRefreshPasses++;break;
                    }
                retainedNotReadySince=double.NaN;
            }
            catch(Exception error){FailOpenRetained(error.GetType().Name+": "+error.Message);}
        }

        private void RetainedReadinessLost(double now,string reason)
        {
            if(double.IsNaN(retainedNotReadySince))retainedNotReadySince=now;
            if((reason!=null&&reason.IndexOf("failed",StringComparison.OrdinalIgnoreCase)>=0)||now-retainedNotReadySince>=RetainedReadinessTimeout)
                FailOpenRetained(reason??"desired decode readiness timed out");
        }

        private void FailOpenRetained(string reason)
        {
            if(retainedStopped)return;
            retainedStopped=true;retainedFailure=reason;
            if(retainedRefresh!=null)retainedRefresh.Running=false;
            foreach(var renderer in retainedOrder)
            {
                if(renderer==null||!retainedDetails.TryGetValue(renderer,out var state))continue;
                try
                {
                    // Validate without mutating enumeration; stable order permits relinquishment.
                    if(ValidateRetainedOwnership(renderer,state)){RevealRetained(renderer,state);RecordHandoffOutcome(renderer,"released");}
                }
                catch(Exception) { /* Keep provenance so Restore can retry exact baseline release. */ }
            }
            retainedDetails.Clear();
            try{RetainedLog?.Invoke("PC retained details failed open: "+reason+"; all retained hides released, retention stopped");}
            catch(Exception) { }
        }

        private bool RestoreRetainedBaseline(Renderer renderer)
        {
            if(!retainedHistory.TryGetValue(renderer,out var state))return false;
            if(state.OwnEnabled&&renderer.enabled==state.ExpectedEnabled&&renderer.enabled!=state.Baseline.Enabled)
                renderer.enabled=state.Baseline.Enabled;
            if(state.OwnForced&&renderer.forceRenderingOff==state.ExpectedForced&&renderer.forceRenderingOff!=state.Baseline.Forced)
                renderer.forceRenderingOff=state.Baseline.Forced;
            return true;
        }
        private void RestoreRetainedDetails()
        {
            foreach(var pair in retainedHistory)if(pair.Key!=null)RestoreRetainedBaseline(pair.Key);
            ClearRetainedDetails();
        }
        private void ResetRetainedBoundary()
        {
            ClearRetainedDetails();
            retainedRefreshPasses=retainedReveals=retainedRehides=retainedVetoOnlyReveals=0;retainedFailure=null;
        }
        private void ClearRetainedDetails()
        {
            retainedDetails.Clear();retainedHistory.Clear();retainedOrder.Clear();retainedRefresh=null;retainedGroupCounter=null;
            buildingRetainedSources=false;retainedStopped=false;retainedGeneration=-1;retainedNotReadySince=double.NaN;
        }
    }
}
