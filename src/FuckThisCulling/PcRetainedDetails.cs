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
        // Runtime refresh visits only retained/followed memberships; it never scans the registry/topology.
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
            // Uncertain follower: Hi-Z reported uncertain/outside for an unowned PC detail, so live bake-group
            // desired visibility decides it. Uncertain is the engine's current request; Transferred means the engine owns it.
            internal bool Follower,Uncertain,InFollowOrder;
            internal List<RetainedSource> Sources=EmptySources;
        }
        // retainedDetails holds every renderer the gate currently controls: startup-retained and followed details.
        private readonly Dictionary<Renderer,RetainedDetail> retainedDetails=new Dictionary<Renderer,RetainedDetail>();
        // Keep restoration provenance after fail-open, relinquishment and engine transfer.
        private readonly Dictionary<Renderer,RetainedDetail> retainedHistory=new Dictionary<Renderer,RetainedDetail>();
        private readonly List<Renderer> retainedOrder=new List<Renderer>();
        private readonly List<Renderer> retainedMutationRenderers=new List<Renderer>();
        private readonly List<Renderer> retainedRearmBuffer=new List<Renderer>();
        private readonly List<RetainedSource> followScratch=new List<RetainedSource>();
        // retainedStopped is permanent for this D boundary; retainedSuspended is a readiness fail-open that resumes.
        private bool buildingRetainedSources,retainedStopped,retainedSuspended,retainedHasStartup;
        private RetainedRefreshCursor retainedRefresh;
        private long retainedGeneration=-1,retainedRearmGeneration=-1,retainedRefreshPasses,retainedReveals,retainedRehides,retainedVetoOnlyReveals,retainedResumptions;
        private Func<PerfectCullingCrossSceneGroup,int> retainedGroupCounter;
        private double retainedNotReadySince=double.NaN;
        private string retainedFailure;
        internal Action<string> RetainedLog;
        private const int RetainedStepsPerFrame=64;
        private const double RetainedReadinessTimeout=5d;
        // Uncertain followers: bounded state, paced evaluation and a small per-frame step budget.
        private struct FollowNode
        {
            internal PerfectCullingCrossSceneGroup Component;
            internal PerfectCullingBakeGroup Group;
            internal int Next;
        }
        private readonly Dictionary<Renderer,int> followHeads=new Dictionary<Renderer,int>();
        private readonly List<FollowNode> followNodes=new List<FollowNode>();
        private readonly Dictionary<PerfectCullingCrossSceneGroup,object> followSyncRoots=new Dictionary<PerfectCullingCrossSceneGroup,object>();
        private readonly List<Renderer> followOrder=new List<Renderer>();
        private RetainedRefreshCursor followRefresh;
        private bool followArmed,followDirty;
        private long followGeneration=-1,followPasses,followStarted,followEnded,followUnresolved,followDisarms;
        private int followCompactAt=1024;
        private double followLogNextRelease,followLogNextResume;
        // Engine registered at least one follow lane; only then does handoff capture the follower membership index.
        internal bool FollowRequested;
        private bool membershipUndecoded,buildingFollowIndex;
        // Renderers mutated by a lifecycle owner this boundary are never followed, even without prior history.
        private readonly HashSet<Renderer> followTombstones=new HashSet<Renderer>();
        private readonly Stack<List<RetainedSource>> followListPool=new Stack<List<RetainedSource>>();
        private static readonly List<RetainedSource> EmptySources=new List<RetainedSource>();
        // The engine sets this only around its explicit Hi-Z-occluded claim of a follower-hidden detail.
        internal bool ClaimFollowers;
        // Follow registrations the engine deferred (per-consume budget) and retries from its overflow queue; a deferred lane is never dropped.
        internal long FollowDeferred;
        private const int FollowerStepsPerFrame=512;
        private string RetainedStatus=>$"; retained={retainedDetails.Count}, retained passes={retainedRefreshPasses}, reveals={retainedReveals}, re-hides={retainedRehides}, veto-only revealed {retainedVetoOnlyReveals}, fail-open={retainedFailure??"none"}, resumed={retainedResumptions}, uncertain follow={(followArmed?"armed":"idle")} tracked={followOrder.Count} started={followStarted} ended={followEnded} passes={followPasses} unresolved-revealed={followUnresolved} capped={FollowDeferred}";

        private void RetainDetail(Renderer renderer)
        {
            if(retainedStopped||retainedDetails.ContainsKey(renderer))return;
            if(snapshot==null||!snapshot.Renderers.TryGetValue(renderer,out var baseline))
                throw new InvalidOperationException("Retained PC detail has no captured baseline");
            // Mirror the seed: applied-hidden baselines are restored verbatim; a desired-only (visible baseline) seed is
            // enabled=false/unforced for CanDisable details and force-off/enabled otherwise.
            bool desiredOnly=baseline.Enabled&&!baseline.Forced,viaEnabled=desiredOnly&&CanDisable(renderer);
            var state=new RetainedDetail{Baseline=baseline,ExpectedEnabled=baseline.Enabled&&!viaEnabled,Sources=new List<RetainedSource>(),
                ExpectedForced=desiredOnly?!viaEnabled:baseline.Forced};
            retainedDetails.Add(renderer,state);retainedHistory[renderer]=state;retainedOrder.Add(renderer);
            retainedHasStartup=true;
            RecordHandoffOutcome(renderer,"retained");
            ValidateRetainedOwnership(renderer,state);
            NotifyDetailHidden(renderer);
        }

        private void ClearFollowIndex()
        {
            followHeads.Clear();followNodes.Clear();followSyncRoots.Clear();
        }

        // Called while the seed traversal captures membership: every CanDisable detail keeps its live bake-group
        // memberships so a later Hi-Z uncertain classification can be handed back to PC visibility.
        private void AddFollowSource(Renderer renderer,RetainedSource source)
        {
            if(!buildingFollowIndex||source.Group==null||ReferenceEquals(source.Component,null)||externalEnabledWriters.Contains(renderer))return;
            followHeads.TryGetValue(renderer,out int next);
            followNodes.Add(new FollowNode{Component=source.Component,Group=source.Group,Next=next});
            followHeads[renderer]=followNodes.Count;
        }

        private void AppendFollowSources(Renderer renderer,List<RetainedSource> into)
        {
            if(preparedLayout==null||!followHeads.TryGetValue(renderer,out int node))return;
            for(;node!=0;node=followNodes[node-1].Next)
            {
                var item=followNodes[node-1];
                if(!followSyncRoots.TryGetValue(item.Component,out var root))
                {root=preparedLayout.VisibilityLock.GetValue(item.Component);followSyncRoots[item.Component]=root;}
                if(root!=null)into.Add(new RetainedSource{Component=item.Component,Group=item.Group,SyncRoot=root});
            }
        }

        private void PrepareRetainedSources()
        {
            if(retainedStopped)return;
            bool hasRetained=retainedDetails.Count>0;
            // The follower index is only captured when the engine registered follow lanes and a desired seed exists.
            bool wantFollow=FollowRequested&&useDesiredSeed&&preparedLayout!=null&&preparedComponents!=null&&preparedComponents.Length>0;
            if(!hasRetained&&!wantFollow)return;
            try
            {
                // Compile once at the ownership boundary: reflection would box an Int32 per source step.
                var component=Expression.Parameter(typeof(PerfectCullingCrossSceneGroup),"component");
                retainedGroupCounter=Expression.Lambda<Func<PerfectCullingCrossSceneGroup,int>>(
                    Expression.Field(component,preparedLayout.GroupCounter),component).Compile();
                foreach(var state in retainedDetails.Values)if(!state.Follower)state.Sources.Clear();
                ClearFollowers();
                membershipUndecoded=false;buildingFollowIndex=wantFollow;
                buildingRetainedSources=true;
                // Membership-only: the seed's desired map and counters are not rewritten.
                CaptureDesiredVisibility(preparedComponents,preparedSwitchers,preparedLayout);
                if(membershipUndecoded)
                {
                    if(hasRetained)FailOpenRetained("cross-scene group has no matching completed decode");
                    else ClearFollowIndex();
                    return;
                }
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
                retainedRefresh=new RetainedRefreshCursor(this,retainedOrder,false);
                followRefresh=new RetainedRefreshCursor(this,followOrder,true);
                // Also correct stale applied-hidden flags on the first paced pass.
                retainedGeneration=-1;followGeneration=-1;
            }
            catch(Exception error){FailOpenRetained("membership capture: "+error.GetType().Name+": "+error.Message);}
            finally{buildingRetainedSources=false;buildingFollowIndex=false;}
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
            if(state.Follower){EndWant(state);RecycleSources(state);}
            retainedDetails.Remove(renderer);
            return false;
        }

        private void RevealRetained(Renderer renderer,RetainedDetail state)
        {
            // Single choke point of every retained/follower exit (reveal, relinquish, fail-open, suspension, lifecycle release, end of follow):
            // the engine re-enables a disabled LODGroup first, before any flag below makes the member drawable.
            DetailDrawable?.Invoke(renderer);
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
            {renderer.enabled=false;state.ExpectedEnabled=false;retainedRehides++;DetailHidden?.Invoke(renderer);}
            else if(state.OwnForced)
            {renderer.forceRenderingOff=true;state.ExpectedForced=true;retainedRehides++;DetailHidden?.Invoke(renderer);}
        }

        // True while the gate holds this renderer in a way the off-screen behind path must not take over: startup-retained
        // (seed baseline accounting, suspend/resume semantics), or an uncertain follower that is currently HIDDEN by PC desired
        // visibility (it needs nothing). A follower that leaves the renderer drawn is releasable (TryReleaseDrawnFollower).
        internal bool ControlsDetail(Renderer renderer)
        {
            if(renderer==null)return false;
            bool hidden=!renderer.enabled||renderer.forceRenderingOff;
            if(retainedDetails.TryGetValue(renderer,out var active))return !active.Follower||hidden;
            return hidden&&retainedHistory.TryGetValue(renderer,out var state)&&state.Follower&&state.Uncertain&&!state.Transferred;
        }
        // Hands a DRAWN uncertain follower to the engine: the follow request ends exactly as for a Hi-Z decision (EndUncertain: no flag
        // written while drawn, baseline untouched, state Transferred, removed from the live set), so the engine's Hide is the only owner.
        // The engine hands the renderer back through FollowUncertain after its restore. False for hidden, startup or unfollowed renderers.
        internal bool TryReleaseDrawnFollower(Renderer renderer)
        {
            if(renderer==null||!renderer.enabled||renderer.forceRenderingOff)return false;
            if(!retainedHistory.TryGetValue(renderer,out var state)||!state.Follower||!state.Uncertain||state.Transferred)return false;
            if(retainedDetails.TryGetValue(renderer,out var active)&&!active.Follower)return false;
            EndUncertain(renderer);
            return state.Transferred;
        }
        internal bool HasRetainedHidden(Renderer renderer)
        {
            return renderer!=null&&retainedDetails.TryGetValue(renderer,out var state)&&
                ValidateRetainedOwnership(renderer,state)&&(!renderer.enabled||renderer.forceRenderingOff);
        }
        // O(1): the gate's own live hide of this detail is still in place: a startup-retained detail or uncertain follower whose flag the gate
        // wrote and still owns, or a PC proxy the handoff suppressed with enabled=false for the whole D boundary. Pure query: never
        // validates, relinquishes or writes.
        internal bool HidesDetail(Renderer renderer)
        {
            if(renderer==null)return false;
            if(!retainedDetails.TryGetValue(renderer,out var state))return snapshot!=null&&!renderer.enabled&&Proxies.Contains(renderer);
            return state.OwnEnabled&&!state.ExpectedEnabled&&!renderer.enabled||state.OwnForced&&state.ExpectedForced&&renderer.forceRenderingOff;
        }
        private void NotifyDetailHidden(Renderer renderer)
        {
            if(DetailHidden!=null&&HidesDetail(renderer))DetailHidden(renderer);
        }
        internal bool ClaimRetainedHidden(Renderer renderer)
        {
            if(!HasRetainedHidden(renderer))return false;
            var state=retainedDetails[renderer];
            // A follower-hidden detail transfers to the engine only through its explicit Hi-Z-occluded claim;
            // ordinary revalidation must not turn an uncertain follow into engine ownership.
            if(state.Follower&&!ClaimFollowers)return false;
            // Startup ownership restores to visible before the gate's native baseline restore.
            // After transfer only the engine writes; our history is used exclusively on exit.
            state.ExpectedEnabled=true;state.ExpectedForced=false;
            state.Transferred=true;
            if(state.Follower)EndWant(state);
            retainedDetails.Remove(renderer);
            RecordHandoffOutcome(renderer,"claimed");
            return true;
        }
        internal void ReleaseRetainedVisible(Renderer renderer)
        {
            if(renderer==null)return;
            if(retainedDetails.TryGetValue(renderer,out var state))
            {
                // A follower stays followed: its Hi-Z lane reports the transitions that end it.
                if(state.Follower)return;
                if(ValidateRetainedOwnership(renderer,state)&&renderer.enabled&&!renderer.forceRenderingOff)
                {state.Transferred=true;retainedDetails.Remove(renderer);RecordHandoffOutcome(renderer,"released");}
                return;
            }
            // While retention is suspended its details are drawn; an eligible Hi-Z entry adopts them so resumption skips them.
            if(retainedSuspended&&retainedHistory.TryGetValue(renderer,out state)&&!state.Follower&&!state.Transferred&&state.OwnEnabled&&state.OwnForced&&
                renderer.enabled&&!renderer.forceRenderingOff&&renderer.enabled==state.ExpectedEnabled&&renderer.forceRenderingOff==state.ExpectedForced)
            {state.Transferred=true;RecordHandoffOutcome(renderer,"released");}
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
            if(renderer==null)return;
            // Tombstone even without history: a mutated renderer must never be followed later in this boundary.
            if(details.Contains(renderer))followTombstones.Add(renderer);
            if(!retainedHistory.TryGetValue(renderer,out var state))return;
            if(!state.Transferred&&ValidateRetainedOwnership(renderer,state))RevealRetained(renderer,state);
            retainedDetails.Remove(renderer);
            // The native lifecycle is now authoritative, including future exit flags.
            // Keeping the old PC baseline would re-hide picked-up/player-owned geometry.
            state.Transferred=true;state.OwnEnabled=state.OwnForced=false;
            if(state.Follower){EndWant(state);RecycleSources(state);}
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

        // One reusable cursor per order list (startup-retained, uncertain-followed); claims remove dictionary entries
        // without invalidating this stable list. Each step reads one source (or retires one empty/dead detail). The last AND
        // source applies its decision in the SAME step, never through a budgeted reveal queue.
        private sealed class RetainedRefreshCursor : IEnumerator
        {
            readonly PcGeometryGate gate;
            readonly List<Renderer> order;
            readonly bool followers;
            int index,sourceIndex;
            long readGeneration=-1;
            bool visible=true;
            internal bool Running;
            internal bool Interrupted;
            internal RetainedRefreshCursor(PcGeometryGate gate,List<Renderer> order,bool followers){this.gate=gate;this.order=order;this.followers=followers;}
            public object Current=>null;
            public void Reset(){index=sourceIndex=0;visible=true;Running=true;Interrupted=false;readGeneration=-1;}
            internal void Abort()
            {
                index=sourceIndex=0;visible=true;readGeneration=-1;Running=false;Interrupted=true;
                if(followers)gate.followGeneration=-1;else gate.retainedGeneration=-1;
            }
            internal void ObserveGeneration(long generation)
            {
                if(generation==readGeneration)return;
                readGeneration=generation;index=sourceIndex=0;visible=true;
            }
            public bool MoveNext()
            {
                if(index>=order.Count){Running=false;return false;}
                var renderer=order[index];
                RetainedDetail state=null;
                if(renderer==null||!gate.retainedDetails.TryGetValue(renderer,out state))
                {gate.retainedDetails.Remove(renderer);index++;sourceIndex=0;visible=true;return true;}
                // The other cursor owns the other kind; one renderer can sit in both orders over time.
                if(state.Follower!=followers){index++;sourceIndex=0;visible=true;return true;}
                if(sourceIndex<state.Sources.Count)
                {
                    if(!gate.TryRetainedSourceVisible(state.Sources[sourceIndex],out bool sourceVisible))
                    {
                        // An undecoded group leaves one followed detail undecidable: fail it open, keep the pass going.
                        if(followers){gate.RevealUnresolvedFollower(renderer,state);index++;sourceIndex=0;visible=true;return true;}
                        Abort();return false;
                    }
                    visible&=sourceVisible;sourceIndex++;
                }
                if(sourceIndex==state.Sources.Count)
                {
                    // A decoder can finish between source reads (including on a worker).
                    // Never combine different generations into a supposedly visible AND.
                    if(gate.decodeCamera!=null)
                    {
                        bool ready=PcDynamicGridPassthrough.DesiredReady(out long current,out _,out _);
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
            if((retainedDetails.Count>0||followOrder.Count>0||retainedSuspended)&&(camera==null||!ReferenceEquals(camera,decodeCamera)))
                FailOpenRetained("gameplay camera observer lost or replaced");
        }

        internal void UpdateRetainedDetails(double now)
        {
            if(snapshot==null||retainedStopped)return;
            if(retainedDetails.Count==0&&!retainedSuspended&&followOrder.Count==0)return;
            try
            {
                if(decodeCamera==null){FailOpenRetained("gameplay camera lost");return;}
                if(!TopologyValid){FailOpenRetained("PC topology changed");return;}
                if(!PcDynamicGridPassthrough.DesiredReady(out long generation,out _,out string reason))
                {
                    retainedRefresh?.Abort();followRefresh?.Abort();
                    // Uncertain follows never outlive their decode: reveal immediately, resume when ready again.
                    DisarmFollowers(now,reason);
                    RetainedReadinessLost(now,reason);
                    return;
                }
                if(retainedSuspended)TryRearmRetained(generation);
                ArmFollowers(now);
                bool startupHealthy=StepStartupRetained(now,generation);
                if(startupHealthy)StepFollowers(generation);
            }
            catch(Exception error){FailOpenRetained(error.GetType().Name+": "+error.Message);}
        }

        // Returns false when the startup pass was interrupted (readiness handling already ran).
        private bool StepStartupRetained(double now,long generation)
        {
            if(retainedRefresh==null)return true;
            if(!retainedRefresh.Running)
            {
                if(generation==retainedGeneration)return true;
                retainedGeneration=generation;retainedRefresh.Reset();
            }
            retainedRefresh.ObserveGeneration(generation);
            // Exactly one fixed budget, even after a hitch or several completed generations.
            for(int step=0;step<RetainedStepsPerFrame;step++)
                if(!retainedRefresh.MoveNext())
                {
                    if(retainedRefresh.Interrupted)
                    {
                        PcDynamicGridPassthrough.DesiredReady(out _,out _,out string interruptedReason);
                        RetainedReadinessLost(now,interruptedReason);
                        return false;
                    }
                    retainedRefreshPasses++;break;
                }
            retainedNotReadySince=double.NaN;
            return true;
        }

        private void RetainedReadinessLost(double now,string reason)
        {
            if(retainedSuspended||!AnyStartupActive())return;
            if(double.IsNaN(retainedNotReadySince))retainedNotReadySince=now;
            if((reason!=null&&reason.IndexOf("failed",StringComparison.OrdinalIgnoreCase)>=0)||now-retainedNotReadySince>=RetainedReadinessTimeout)
                SuspendRetained(reason??"desired decode readiness timed out");
        }

        private bool AnyStartupActive()
        {
            if(!retainedHasStartup)return false;
            foreach(var state in retainedDetails.Values)if(!state.Follower)return true;
            retainedHasStartup=false;return false;
        }

        private void ReleaseRetainedKind(List<Renderer> order,bool followers)
        {
            foreach(var renderer in order)
            {
                if(renderer==null||!retainedDetails.TryGetValue(renderer,out var state)||state.Follower!=followers)continue;
                try
                {
                    // Validate without mutating enumeration; stable order permits relinquishment.
                    if(ValidateRetainedOwnership(renderer,state)){RevealRetained(renderer,state);RecordHandoffOutcome(renderer,"released");}
                }
                catch(Exception) { /* Keep provenance so Restore can retry exact baseline release. */ }
                retainedDetails.Remove(renderer);
            }
        }

        // Readiness fail-open: release every startup retained hide (exact baselines stay in history) but remain
        // resumable. Camera loss, topology change and real refresh errors still stop retention (FailOpenRetained).
        private void SuspendRetained(string reason)
        {
            if(retainedStopped||retainedSuspended)return;
            retainedSuspended=true;retainedFailure=reason;retainedRearmGeneration=-1;retainedNotReadySince=double.NaN;
            if(retainedRefresh!=null)retainedRefresh.Running=false;
            ReleaseRetainedKind(retainedOrder,false);
            retainedHasStartup=false;
            try{RetainedLog?.Invoke("PC retained details failed open: "+reason+"; all retained hides released, retention suspended until completed desired decode is ready again");}
            catch(Exception) { }
        }

        // Re-derive the still-unclaimed bake-backed set once per completed decode: same eligibility as the original
        // retention, minus Hi-Z claims, lifecycle releases and renderers another owner wrote while suspended.
        private void TryRearmRetained(long generation)
        {
            if(generation==retainedRearmGeneration)return;
            retainedRearmGeneration=generation;
            var candidates=retainedRearmBuffer;candidates.Clear();
            foreach(var renderer in retainedOrder)
            {
                if(renderer==null||!retainedHistory.TryGetValue(renderer,out var state)||state.Follower||state.Transferred||!state.OwnEnabled||!state.OwnForced||
                    state.Sources.Count==0||retainedDetails.ContainsKey(renderer))continue;
                // A mismatch means the engine or another owner wrote the renderer after fail-open: not ours to re-hide.
                if(renderer.enabled!=state.ExpectedEnabled||renderer.forceRenderingOff!=state.ExpectedForced)continue;
                foreach(var source in state.Sources)
                    if(!TryRetainedSourceVisible(source,out _)){candidates.Clear();return;}
                candidates.Add(renderer);
            }
            // The whole membership read must belong to one completed decode.
            if(!PcDynamicGridPassthrough.DesiredReady(out long confirmed,out _,out _)||confirmed!=generation)
            {candidates.Clear();retainedRearmGeneration=-1;return;}
            int count=candidates.Count;
            foreach(var renderer in candidates){retainedDetails.Add(renderer,retainedHistory[renderer]);RecordHandoffOutcome(renderer,"retained");NotifyDetailHidden(renderer);}
            candidates.Clear();
            retainedSuspended=false;retainedNotReadySince=double.NaN;
            if(count==0)return;
            string previous=retainedFailure;
            retainedHasStartup=true;retainedFailure=null;retainedResumptions++;
            // Paced live bake-group refresh re-hides at the normal 64-step frame budget; nothing is hidden here.
            retainedGeneration=-1;
            try{RetainedLog?.Invoke("PC retained details resumed: "+count+" unclaimed bake-backed details re-armed at decode generation "+generation+" after readiness loss ("+previous+")");}
            catch(Exception) { }
        }

        private void FailOpenRetained(string reason)
        {
            if(retainedStopped)return;
            retainedStopped=true;retainedFailure=reason;retainedSuspended=false;
            if(retainedRefresh!=null)retainedRefresh.Running=false;
            if(followRefresh!=null)followRefresh.Running=false;
            followArmed=false;
            ReleaseRetainedKind(retainedOrder,false);
            ClearFollowers();
            retainedDetails.Clear();
            try{RetainedLog?.Invoke("PC retained details failed open: "+reason+"; all retained hides released, retention stopped");}
            catch(Exception) { }
        }

        // ---- Hi-Z uncertain PC details follow PC live desired visibility ----
        // The engine reports unowned CanDisable details whose Hi-Z lane is uncertain/outside. While completed matching
        // desired decode is ready the gate hides them while any bake group's completed desired decode hides them (the same
        // AND-visibility rule as retained details; switcher/cell terms stay frozen in D); otherwise they stay drawn exactly
        // as before. Visible reveals immediately; occluded follower-hidden details transfer to the engine through ClaimRetainedHidden.
        internal void FollowUncertain(Renderer renderer)
        {
            if(renderer==null||snapshot==null||retainedStopped||followHeads.Count==0||followTombstones.Contains(renderer))return;
            if(retainedDetails.TryGetValue(renderer,out var active)&&active.Follower)return;
            // Engine-owned, externally hidden or inactive renderers are not drawn: nothing to hand back.
            if(!renderer.enabled||renderer.forceRenderingOff||!renderer.gameObject.activeInHierarchy||!CanDisable(renderer))return;
            // A detail without a live bake membership has nothing to follow; never create provenance for it.
            followScratch.Clear();AppendFollowSources(renderer,followScratch);
            if(followScratch.Count==0)return;
            bool wanted=false;
            // No state cap: follower state is keyed by renderer and only renderers with a captured bake membership
            // (followHeads) reach here, so it is bounded by the follow-eligible PC detail population.
            if(!retainedHistory.TryGetValue(renderer,out var state))
            {
                if(!snapshot.Renderers.TryGetValue(renderer,out var baseline))return;
                state=new RetainedDetail{Baseline=baseline,Follower=true};
                retainedHistory[renderer]=state;
            }
            // Lifecycle/ownership loss is permanent; an unclaimed startup-retained detail still belongs to startup retention.
            else if(!state.OwnEnabled||!state.OwnForced||!state.Transferred&&!state.Follower)return;
            else if(state.Follower&&state.Uncertain&&!state.Transferred)wanted=true;
            if(ReferenceEquals(state.Sources,EmptySources))state.Sources=followListPool.Count>0?followListPool.Pop():new List<RetainedSource>(2);
            state.Sources.Clear();state.Sources.AddRange(followScratch);followScratch.Clear();
            state.Follower=true;state.Transferred=false;
            state.Uncertain=true;
            state.ExpectedEnabled=true;state.ExpectedForced=false;
            if(!wanted)followStarted++;
            bool restart=true;
            if(!state.InFollowOrder){followOrder.Add(renderer);state.InFollowOrder=true;restart=followRefresh==null||!followRefresh.Running;}
            if(restart)followDirty=true;
            if(followArmed)retainedDetails[renderer]=state;
        }

        // The follow request ends; counted once however it ends (claimed, revealed, relinquished or lifecycle-released).
        private void EndWant(RetainedDetail state)
        {
            if(!state.Follower||!state.Uncertain)return;
            state.Uncertain=false;followEnded++;
        }

        // Followers keep a pooled source list only while followed; dead/ended states return it.
        private void RecycleSources(RetainedDetail state)
        {
            if(ReferenceEquals(state.Sources,EmptySources))return;
            state.Sources.Clear();followListPool.Push(state.Sources);state.Sources=EmptySources;
        }

        // Reveal every follower, drop follower state and the membership index; history keeps exact baselines and a later
        // valid preparation (PrepareRetainedSources) re-derives the index.
        private void ClearFollowers()
        {
            ReleaseRetainedKind(followOrder,true);
            foreach(var renderer in followOrder)
                if(renderer!=null&&retainedHistory.TryGetValue(renderer,out var state)&&state.Follower)
                {state.Uncertain=false;state.InFollowOrder=false;state.Transferred=true;RecycleSources(state);}
            followOrder.Clear();followArmed=followDirty=false;followGeneration=-1;
            if(followRefresh!=null)followRefresh.Running=false;
            ClearFollowIndex();
        }

        // Hi-Z decided (visible, or occluded without an engine claim): the follow ends and the engine lane owns the renderer.
        internal void EndUncertain(Renderer renderer)
        {
            if(renderer==null||!retainedHistory.TryGetValue(renderer,out var state)||!state.Follower||state.Transferred)return;
            EndWant(state);
            if(retainedDetails.TryGetValue(renderer,out var active)&&ReferenceEquals(active,state))
            {
                if(ValidateRetainedOwnership(renderer,state))RevealRetained(renderer,state);
                retainedDetails.Remove(renderer);
            }
            state.Transferred=true;
        }

        private void RevealUnresolvedFollower(Renderer renderer,RetainedDetail state)
        {
            followUnresolved++;
            if(ValidateRetainedOwnership(renderer,state))RevealRetained(renderer,state);
        }

        // Release and resume are rate limited independently so a start-up resume line never hides the first release line.
        private void FollowLog(double now,string message,bool release)
        {
            if(release){if(now<followLogNextRelease)return;followLogNextRelease=now+5d;}
            else{if(now<followLogNextResume)return;followLogNextResume=now+5d;}
            try{RetainedLog?.Invoke("PC uncertain-detail follow "+message);}
            catch(Exception) { }
        }

        private void DisarmFollowers(double now,string reason)
        {
            if(!followArmed)return;
            followArmed=false;followDisarms++;
            int released=0;
            foreach(var renderer in followOrder)
            {
                if(renderer==null||!retainedDetails.TryGetValue(renderer,out var state)||!state.Follower)continue;
                try
                {
                    if(ValidateRetainedOwnership(renderer,state)){RevealRetained(renderer,state);released++;}
                }
                catch(Exception) { }
                retainedDetails.Remove(renderer);
            }
            if(released>0)FollowLog(now,"released "+released+" details immediately: "+(reason??"desired decode readiness lost")+"; resumes when completed desired decode is ready",true);
        }

        private void ArmFollowers(double now)
        {
            if(followArmed)return;
            followArmed=true;int armed=0;
            foreach(var renderer in followOrder)
            {
                if(renderer==null||!retainedHistory.TryGetValue(renderer,out var state)||!state.Follower||!state.Uncertain||state.Transferred||
                    !state.OwnEnabled||!state.OwnForced||retainedDetails.ContainsKey(renderer))continue;
                // Hidden by the engine or an external owner while disarmed: not ours to follow.
                if(!renderer.enabled||renderer.forceRenderingOff)continue;
                state.ExpectedEnabled=true;state.ExpectedForced=false;
                retainedDetails.Add(renderer,state);armed++;
            }
            followDirty=true;
            if(armed>0)FollowLog(now,"resumed for "+armed+" details",false);
        }

        private void StepFollowers(long generation)
        {
            if(!followArmed||followRefresh==null||followOrder.Count==0)return;
            if(!followRefresh.Running)
            {
                if(generation==followGeneration&&!followDirty)return;
                followGeneration=generation;followDirty=false;CompactFollowOrder();followRefresh.Reset();
            }
            followRefresh.ObserveGeneration(generation);
            for(int step=0;step<FollowerStepsPerFrame;step++)
                if(!followRefresh.MoveNext()){if(!followRefresh.Interrupted)followPasses++;break;}
        }

        // Drop entries that no longer want following; their history stays for exact exit restoration.
        private void CompactFollowOrder()
        {
            if(followOrder.Count<followCompactAt)return;
            int kept=0;RetainedDetail state;
            for(int i=0;i<followOrder.Count;i++)
            {
                var renderer=followOrder[i];
                if(renderer!=null&&retainedHistory.TryGetValue(renderer,out state))
                {
                    if(state.Follower&&state.Uncertain&&!state.Transferred&&state.OwnEnabled&&state.OwnForced){followOrder[kept++]=renderer;continue;}
                    state.InFollowOrder=false;
                }
            }
            followOrder.RemoveRange(kept,followOrder.Count-kept);
            followCompactAt=Math.Max(1024,kept*2);
        }

        private bool RestoreRetainedBaseline(Renderer renderer)
        {
            if(!retainedHistory.TryGetValue(renderer,out var state))return false;
            if(state.OwnEnabled&&renderer.enabled==state.ExpectedEnabled&&renderer.enabled!=state.Baseline.Enabled)
                renderer.enabled=state.Baseline.Enabled;
            if(state.OwnForced&&renderer.forceRenderingOff==state.ExpectedForced&&renderer.forceRenderingOff!=state.Baseline.Forced)
                renderer.forceRenderingOff=state.Baseline.Forced;
            // Followers exist only for renderers the generic path would restore; keep its exact shadow baseline
            // unless ownership was relinquished or lifecycle-released.
            if(state.Follower&&state.OwnEnabled&&state.OwnForced&&state.Baseline.ShadowCaptured&&renderer.shadowCastingMode!=state.Baseline.Shadow)
                renderer.shadowCastingMode=state.Baseline.Shadow;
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
            retainedRefreshPasses=retainedReveals=retainedRehides=retainedVetoOnlyReveals=retainedResumptions=0;retainedFailure=null;
            followPasses=followStarted=followEnded=followUnresolved=followDisarms=0;FollowDeferred=0;followLogNextRelease=followLogNextResume=0;
        }
        private void ClearRetainedDetails()
        {
            retainedDetails.Clear();retainedHistory.Clear();retainedOrder.Clear();retainedRefresh=null;retainedGroupCounter=null;retainedRearmBuffer.Clear();
            buildingRetainedSources=false;retainedStopped=false;retainedSuspended=false;retainedHasStartup=false;retainedGeneration=-1;retainedRearmGeneration=-1;retainedNotReadySince=double.NaN;
            followOrder.Clear();followRefresh=null;followArmed=followDirty=false;followGeneration=-1;followCompactAt=1024;ClaimFollowers=false;
            followTombstones.Clear();followListPool.Clear();
            ClearFollowIndex();
        }
    }
}
