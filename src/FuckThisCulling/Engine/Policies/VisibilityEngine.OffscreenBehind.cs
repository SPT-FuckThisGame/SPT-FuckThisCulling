using System.Collections.Generic;
using FuckThisCulling.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

// Behind hides ([Experiments] OffscreenBehindHides, default on): a slow, bounded queue that hides static renderers BEHIND the camera
// WITHOUT occlusion proof. The GPU classifies state 3 boxes whose whole footprint lies outside a world-yaw cone (frustum yaw
// half-extent + 30 degrees) as reasons 48..55 (far, bucket 0 = directly behind), or 56 (behind but inside the minimum radius;
// holds an existing hide, never starts one). The delta cache reports those transitions for flagged lanes; this file queues far
// lanes into eight intrusive priority lists and applies a few per frame through the ordinary Hide/Restore path, so every
// ownership, shadow, DisabledLods and restore rule applies. A behind hide (Entry.behindHide) reveals the moment its lane is
// anything but behind (margin, in view, visible, uncertain, near zone) and on every existing lifecycle/age/restore path.
internal sealed partial class VisibilityEngine
{
    private sealed partial class Entry
    {
        internal bool behindLane, behindQueued, behindHide;
        internal int behindPrevious = -1, behindNext = -1, behindHiddenIndex, behindVersion, behindGeneration;
        internal byte behindBucket = BehindBuckets - 1;
    }
    internal const float BehindMarginDegrees = 30f;
    internal const int BehindBuckets = 8;
    internal const int BehindReasonFirst = 48;
    internal const int BehindReasonNear = 56;
    private static readonly int BehindEnabledId = Shader.PropertyToID("BehindEnabled");
    private static readonly int BehindConeId = Shader.PropertyToID("BehindCone");
    private static readonly int BehindParamsId = Shader.PropertyToID("BehindParams");
    // Lazily created: reflection-built engines skip field initializers.
    private int[] _behindHeads, _behindTails;
    private List<int> _behindHidden;
    private int _behindQueuedCount, _behindFrameApplied, _behindFrameVisits;
    private bool _behindActive;
    internal long BehindQueuedTotal, BehindAppliedTotal, BehindRevealedTotal, BehindFollowerTakeovers;
    internal int BehindHiddenCount => _behindHidden == null ? 0 : _behindHidden.Count;
    internal int BehindQueuedCount => _behindQueuedCount;
    internal bool BehindActive => _behindActive;
    private bool BehindSetting => _host.OffscreenBehindHides?.Value ?? false;
    // The AcceptableValueRange on the entry bounds the setting; no re-clamp here.
    private int BehindPerFrame => _host.OffscreenBehindHidesPerFrame?.Value ?? SettingDefaults.OffscreenBehindHidesPerFrame;

    // Camera yaw cone for one dispatch. False (feature disabled for this dispatch) when the projection is unusable, the camera looks
    // nearly straight up/down, the frustum can contain the vertical, or frustum yaw half-extent + margin reaches 180 degrees.
    internal static bool TryBehindCone(Quaternion rotation, Matrix4x4 projection, out Vector4 cone, out float bucketScale)
    {
        cone = Vector4.zero;
        bucketScale = 0;
        float mx = Mathf.Abs(projection.m00), my = Mathf.Abs(projection.m11);
        if (!(mx > 1e-6f) || !(my > 1e-6f) || float.IsInfinity(mx) || float.IsInfinity(my))
            return false;
        float tx = 1f / mx, ty = 1f / my;
        var forward = rotation * Vector3.forward;
        float length = Mathf.Sqrt(forward.x * forward.x + forward.z * forward.z);
        if (!(length > .2f))
            return false;
        float ax = forward.x / length, az = forward.z / length;
        var inverse = Quaternion.Inverse(rotation);
        for (int s = -1; s <= 1; s += 2)
        {
            var up = inverse * new Vector3(0, s, 0);
            if (up.z > 0 && Mathf.Abs(up.x) <= tx * up.z + 1e-3f && Mathf.Abs(up.y) <= ty * up.z + 1e-3f)
                return false;
        }
        float widest = 0;
        for (int n = 0; n < 4; n++)
        {
            var corner = rotation * new Vector3((n & 1) == 0 ? -tx : tx, (n & 2) == 0 ? -ty : ty, 1f);
            float horizontal = Mathf.Sqrt(corner.x * corner.x + corner.z * corner.z);
            if (!(horizontal > 1e-3f))
                return false;
            float yaw = Mathf.Acos(Mathf.Clamp((corner.x * ax + corner.z * az) / horizontal, -1f, 1f));
            if (float.IsNaN(yaw))
                return false;
            widest = Mathf.Max(widest, yaw);
        }
        float half = widest + BehindMarginDegrees * Mathf.Deg2Rad;
        if (!(half < Mathf.PI - .02f))
            return false;
        cone = new Vector4(ax, az, Mathf.Cos(half), Mathf.Sin(half));
        bucketScale = BehindBuckets / (Mathf.PI - half);
        return true;
    }
    // Bound disabled (zero enable flag) for the optic merge, outside mode D, while the setting is off or without a usable cone.
    private void BindBehind(CommandBuffer cb, Slot slot, bool optic)
    {
        var cone = Vector4.zero;
        float scale = 0, minimum = 0;
        bool on = false;
        if (!optic && slot != null && _behindActive && _host.Mode == TestMode.D && TryBehindCone(slot.rotation, slot.queryProjection, out cone, out scale))
        {
            // Range-bounded by the entry; only a non-finite value (hot path, per dispatch) must not reach the shader.
            on = true;
            minimum = _host.OffscreenBehindMinDistanceMetres?.Value ?? SettingDefaults.OffscreenBehindMinDistanceMetres;
            if (float.IsNaN(minimum) || float.IsInfinity(minimum))
                minimum = SettingDefaults.OffscreenBehindMinDistanceMetres;
        }
        cb.SetComputeIntParam(_shader, BehindEnabledId, on ? 1 : 0);
        cb.SetComputeVectorParam(_shader, BehindConeId, cone);
        cb.SetComputeVectorParam(_shader, BehindParamsId, new Vector4(scale, minimum, 0, 0));
    }

    // Called every consume. Turning the setting off reveals every behind hide immediately; turning it on flags and revisits every eligible lane.
    private void SyncBehindSetting(bool debugVisible)
    {
        bool want = BehindSetting;
        if (want == _behindActive)
            return;
        _behindActive = want;
        _deltaCache?.SetBehindTracking(want);
        if (!want)
        {
            RevealAllBehind(!debugVisible);
            ClearBehindQueue();
        }
        if (_deltaCache != null && _classificationCacheReady)
            for (int i = 0; i < _entries.Count; i++)
                SyncBehind(i);
    }
    // Static, registered, valid, not loot/interactive/window/driven. Ownership is deliberately NOT part of the lane flag: an owned
    // behind hide must keep reporting its behind->margin transition.
    private bool BehindLaneEligible(int index, Entry e) =>
        !e.dynamic && !e.retired && !e.proxy && !e.sky && !e.attachedToPlayer && e.renderer != null && _boxes[index].valid == 1 &&
        e.loot == null && e.interactive == null && e.window == null && e.body == null && e.animator == null && e.animation == null;
    private void SyncBehind(int index)
    {
        if (_deltaCache == null)
            return;
        var e = _entries[index];
        bool lane = _behindActive && BehindLaneEligible(index, e);
        e.behindLane = lane;
        _deltaCache.SetBehind(index, lane);
        if (!lane && e.behindQueued)
            BehindDequeue(index);
    }
    // New behind hides only: unowned by the engine and by the PC gate (startup-retained, uncertain follower).
    private bool BehindCandidate(int index, Entry e)
    {
        if (!_behindActive || !e.behindLane || e.owned || e.retired || e.renderer == null || _boxes[index].valid != 1)
            return false;
        return _pc == null || !_pc.ControlsDetail(e.renderer);
    }

    // Reason bucket of a far lane from the packet being consumed; fallback is the lowest priority.
    private int BehindBucket(uint[] data, int index, int fallback)
    {
        int raw = -1;
        if (data != null)
        {
            int word = 4 + index / 4;
            if (word < data.Length)
                raw = (int)((data[word] >> ((index & 3) * 8)) & 255u);
        }
        if (raw < 0)
            return fallback;
        int reason = raw >> 2;
        return reason >= BehindReasonFirst && reason < BehindReasonFirst + BehindBuckets ? reason - BehindReasonFirst : fallback;
    }
    // Per changed lane after the ordinary action mapping: queue far-behind candidates, dequeue everything else.
    private void BehindObserve(int index, Entry e, byte state, bool far, uint[] data)
    {
        if (state == 3 && far && BehindCandidate(index, e))
        {
            BehindEnqueue(index, e, BehindBucket(data, index, e.behindBucket));
            return;
        }
        if (e.behindQueued)
            BehindDequeue(index);
    }

    private void EnsureBehindQueues()
    {
        if (_behindHeads != null)
            return;
        _behindHeads = new int[BehindBuckets];
        _behindTails = new int[BehindBuckets];
        for (int b = 0; b < BehindBuckets; b++)
            _behindHeads[b] = _behindTails[b] = -1;
        if (_behindHidden == null)
            _behindHidden = new List<int>();
    }
    private void BehindEnqueue(int index, Entry e, int bucket)
    {
        EnsureBehindQueues();
        e.behindVersion = e.version;
        e.behindGeneration = _generation;
        if (e.behindQueued)
        {
            if (e.behindBucket == bucket)
                return;
            BehindUnlink(e);
        }
        e.behindBucket = (byte)bucket;
        e.behindNext = -1;
        e.behindPrevious = _behindTails[bucket];
        if (_behindTails[bucket] >= 0)
            _entries[_behindTails[bucket]].behindNext = index;
        else
            _behindHeads[bucket] = index;
        _behindTails[bucket] = index;
        e.behindQueued = true;
        _behindQueuedCount++;
        BehindQueuedTotal++;
        Metrics?.Add(RuntimeMetrics.Counter.BehindQueued);
    }
    private void BehindUnlink(Entry e)
    {
        int bucket = e.behindBucket;
        if (e.behindPrevious >= 0)
            _entries[e.behindPrevious].behindNext = e.behindNext;
        else
            _behindHeads[bucket] = e.behindNext;
        if (e.behindNext >= 0)
            _entries[e.behindNext].behindPrevious = e.behindPrevious;
        else
            _behindTails[bucket] = e.behindPrevious;
        e.behindPrevious = e.behindNext = -1;
        e.behindQueued = false;
        _behindQueuedCount--;
    }
    private void BehindDequeue(int index)
    {
        var e = _entries[index];
        if (e.behindQueued)
            BehindUnlink(e);
    }
    private void ClearBehindQueue()
    {
        if (_behindHeads == null)
            return;
        for (int b = 0; b < BehindBuckets; b++)
            while (_behindHeads[b] >= 0)
                BehindUnlink(_entries[_behindHeads[b]]);
    }
    // An entry restored without proof loss (all-restore, age expiry) stays a behind candidate while its lane still reports far-behind.
    private void BehindRequeue(int index)
    {
        if (_deltaCache == null)
            return;
        var e = _entries[index];
        if (BehindCandidate(index, e) && _deltaCache.GetRawState(index) == 3 && _deltaCache.IsBehindFar(index))
            BehindEnqueue(index, e, e.behindBucket);
    }

    private void RemoveBehindHidden(int index, Entry e)
    {
        if (_behindHidden == null || e.behindHiddenIndex >= _behindHidden.Count || _behindHidden[e.behindHiddenIndex] != index)
            return;
        int tail = _behindHidden[_behindHidden.Count - 1];
        _behindHidden[e.behindHiddenIndex] = tail;
        _entries[tail].behindHiddenIndex = e.behindHiddenIndex;
        _behindHidden.RemoveAt(_behindHidden.Count - 1);
    }
    // Called by Restore for every ownership end of a behind hide.
    private void EndBehindHide(int index, Entry e)
    {
        e.behindHide = false;
        RemoveBehindHidden(index, e);
        BehindRevealedTotal++;
        Metrics?.Add(RuntimeMetrics.Counter.BehindRevealed);
    }
    // Proven occluded in view by the ordinary path: the hide stays, now as an ordinary hide (held while outside, held-glimpse rules apply).
    private void ConvertBehindHide(int index, Entry e)
    {
        if (!e.behindHide)
            return;
        e.behindHide = false;
        RemoveBehindHidden(index, e);
        SyncHeldBit(index);
    }
    private void RevealAllBehind(bool follow)
    {
        if (_behindHidden == null)
            return;
        while (_behindHidden.Count > 0)
        {
            int index = _behindHidden[_behindHidden.Count - 1];
            var e = _entries[index];
            if (e.owned)
                Restore(index);
            else if (e.behindHide)
            {
                e.behindHide = false;
                RemoveBehindHidden(index, e);
            }
            else
                RemoveBehindHidden(index, e);
            if (follow)
                PcFollowAfterRestore(index);
        }
    }
    // After a restore (not a reveal through the consume loop) the renderer is drawn and unowned: PC follow lanes go back to the follower.
    private void BehindHandBack(int index)
    {
        if (_pc != null && !_disposed && !EffectiveDebugVisible)
            PcFollowAfterRestore(index);
    }

    // Slow queue pump, after the normal hide pump. The caller has already excluded debug-visible and hold-new-occlusion consumes.
    private void ApplyBehindHides()
    {
        if (!_behindActive || _behindQueuedCount == 0 || Frozen || _disposed || _invalid)
            return;
        BeginSuppressionBudget();
        int budget = BehindPerFrame, visits = budget * 4;
        for (int bucket = 0; bucket < BehindBuckets && _behindFrameApplied < budget && _behindFrameVisits < visits; bucket++)
        {
            while (_behindHeads[bucket] >= 0 && _behindFrameApplied < budget && _behindFrameVisits < visits)
            {
                int index = _behindHeads[bucket];
                var e = _entries[index];
                BehindUnlink(e);
                _behindFrameVisits++;
                if (!BehindStillValid(index, e) || !ValidatePendingGeometry(index))
                    continue;
                // A drawn uncertain follower is released first (single owner); Hide then uses the ordinary PC-detail flavour.
                // Hide's own preconditions are checked beforehand so a release is never followed by a refusal.
                var r = e.renderer;
                bool released = false;
                if (_pc != null && e.pcFollow && r.enabled && !r.forceRenderingOff && (e.gameObject ?? r.gameObject).activeInHierarchy)
                {
                    released = _pc.TryReleaseDrawnFollower(r);
                    if (released)
                        BehindFollowerTakeovers++;
                }
                // Set before Hide so the held-glimpse bit never covers a hide without occlusion proof; a stale metric session
                // reports "age unknown" instead of a bogus queue age.
                e.behindHide = true;
                e.metricSession = 0;
                Hide(index);
                if (!e.owned)
                {
                    e.behindHide = false;
                    if (released)
                        BehindHandBack(index);
                    continue;
                }
                EnsureBehindQueues();
                e.behindHiddenIndex = _behindHidden.Count;
                _behindHidden.Add(index);
                _behindFrameApplied++;
                BehindAppliedTotal++;
                Metrics?.Add(RuntimeMetrics.Counter.BehindApplied);
            }
        }
    }
    // Revalidation immediately before applying: still a candidate, version/generation unchanged, and the latest raw state still far-behind.
    private bool BehindStillValid(int index, Entry e)
    {
        if (!BehindCandidate(index, e) || e.version != e.behindVersion)
            return false;
        if (e.behindGeneration != _generation)
        {
            // Proof of the old packet generation is void; make the lane report again from the next packet instead of losing it.
            _deltaCache?.Invalidate(index);
            return false;
        }
        return _deltaCache != null && _deltaCache.GetRawState(index) == 3 && _deltaCache.IsBehindFar(index);
    }
}
