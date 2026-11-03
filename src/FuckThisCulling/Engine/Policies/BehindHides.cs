using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// Off-screen behind hides (<c>[Experiments] OffscreenBehindHides</c>, default on): a slow, bounded queue that hides static renderers BEHIND the
/// camera WITHOUT occlusion proof.
/// </summary>
/// <remarks>
/// <para>
/// The GPU classifies state 3 boxes whose whole footprint lies outside a world-yaw cone (frustum yaw half-extent + 30 degrees) as reasons 48..55
/// (far, bucket 0 = directly behind), or 56 (behind but inside the minimum radius; holds an existing hide, never starts one). The delta cache reports
/// those transitions for flagged lanes; this component queues far lanes into eight intrusive priority lists and hands a few per frame to the engine's
/// pump loop, which applies them through <see cref="RendererSuppression.Hide"/> so every ownership, shadow, DisabledLods and restore rule applies.
/// A behind hide (<see cref="HideKind.Behind"/> in the <see cref="SuppressionLedger"/>) reveals the moment its lane is anything but behind (margin,
/// in view, visible, uncertain, near zone) and on every existing lifecycle/age/restore path.
/// </para>
/// <para>
/// Owns the per-slot lane flag, the queue links with their version/generation stamp and bucket, the bucket heads and tails, the per-frame budget
/// and the counters. It only reads the registry, the boxes, the ledger and the PC gate; it never writes a renderer or the ledger. The queue stores bare
/// slot indices and stamps each with the registry version and the packet generation at enqueue (rule 3a stamp); <see cref="TryDequeue"/> compares both
/// before the caller mutates anything, and <see cref="Dequeue"/> purges a slot before its version changes. Main thread only.
/// </para>
/// </remarks>
internal sealed class BehindHides
{
    #region Constants

    /// <summary>Degrees added on each side of the frustum's yaw half-extent; nothing inside the resulting cone is ever hidden.</summary>
    internal const float MarginDegrees = 30f;

    /// <summary>The number of priority lists (GPU reasons 48..55).</summary>
    internal const int Buckets = 8;

    /// <summary>The first GPU reason of a far-behind lane (bucket 0).</summary>
    internal const int ReasonFirst = 48;

    /// <summary>The GPU reason of a lane behind but inside the minimum radius (holds, never starts a hide).</summary>
    internal const int ReasonNear = 56;

    // A visit is charged for every popped slot, valid or not; it bounds the pump when the head of the queue keeps failing validation.
    private const int VisitsPerHide = 4;

    private static readonly int EnabledId = Shader.PropertyToID("BehindEnabled");
    private static readonly int ConeId = Shader.PropertyToID("BehindCone");
    private static readonly int ParamsId = Shader.PropertyToID("BehindParams");

    #endregion

    #region Construction

    private readonly PluginSettings _settings;
    private readonly RendererRegistry _registry;
    private readonly QueryBoxes _boxes;
    private readonly SuppressionLedger _ledger;
    // Null when the engine runs without a PC gate: no renderer is ever controlled by it.
    private readonly PcGeometryGate _gate;
    private readonly int[] _heads = new int[Buckets];
    private readonly int[] _tails = new int[Buckets];
    private bool[] _lane;
    private bool[] _queued;
    private int[] _previous;
    private int[] _next;
    private int[] _version;
    private int[] _generation;
    private byte[] _bucket;
    private int _frameApplied, _frameVisits;
    private int _budget, _visitLimit, _cursor;

    /// <summary>Creates the component with empty queues and no per-slot storage; <see cref="Allocate"/> sizes it.</summary>
    /// <param name="settings">The plugin settings; the behind switch, its per-frame budget and its minimum distance are read live.</param>
    /// <param name="registry">The slot registry the lane eligibility and the version stamp read.</param>
    /// <param name="boxes">The query boxes whose validity gates every lane and candidate.</param>
    /// <param name="ledger">The suppression ledger; a slot the engine owns is never a new candidate.</param>
    /// <param name="gate">The PC gate whose <c>Retained.ControlsDetail</c> excludes startup-retained details and hidden followers; null when the engine has no gate.</param>
    internal BehindHides(PluginSettings settings, RendererRegistry registry, QueryBoxes boxes, SuppressionLedger ledger, PcGeometryGate gate)
    {
        _settings = settings;
        _registry = registry;
        _boxes = boxes;
        _ledger = ledger;
        _gate = gate;
        for (int b = 0; b < Buckets; b++)
            _heads[b] = _tails[b] = -1;
    }

    /// <summary>Sizes the per-slot storage to the sealed slot capacity. Every slot starts as a non-lane, unqueued slot in the lowest-priority bucket.</summary>
    /// <param name="capacity">The registry capacity.</param>
    internal void Allocate(int capacity)
    {
        _lane = new bool[capacity];
        _queued = new bool[capacity];
        _previous = new int[capacity];
        _next = new int[capacity];
        _version = new int[capacity];
        _generation = new int[capacity];
        _bucket = new byte[capacity];
        for (int slot = 0; slot < capacity; slot++)
            ResetSlot(slot);
    }

    /// <summary>
    /// A slot reused by a different renderer starts like a new one: no lane, unqueued, lowest-priority bucket. The caller has purged the slot with
    /// <see cref="Dequeue"/> before its version changed, so no queue link points at it.
    /// </summary>
    /// <param name="slot">The reused slot.</param>
    internal void ResetSlot(int slot)
    {
        _lane[slot] = false;
        _queued[slot] = false;
        _previous[slot] = _next[slot] = -1;
        _version[slot] = _generation[slot] = 0;
        _bucket[slot] = Buckets - 1;
    }

    #endregion

    #region State

    /// <summary>Whether the feature is on (the setting as last synchronized by <see cref="SyncSetting"/>).</summary>
    internal bool Active { get; private set; }

    /// <summary>The number of queued slots.</summary>
    internal int QueuedCount { get; private set; }

    /// <summary>Enqueues counted; re-enqueueing a queued slot into the bucket it already sits in is not counted again.</summary>
    internal long QueuedTotal { get; private set; }

    /// <summary>Behind hides applied.</summary>
    internal long AppliedTotal { get; private set; }

    /// <summary>Drawn uncertain followers released to the engine by a behind hide.</summary>
    internal long FollowerTakeovers { get; private set; }

    /// <summary>Whether the slot is a behind lane (reports behind/margin/hold transitions).</summary>
    /// <param name="slot">The slot.</param>
    internal bool IsLane(int slot) => _lane[slot];

    /// <summary>Whether the slot is queued.</summary>
    /// <param name="slot">The slot.</param>
    internal bool IsQueued(int slot) => _queued[slot];

    /// <summary>Reads the live setting. The caller applies the consequences of a change (delta-cache tracking, reveal, lane resync).</summary>
    /// <returns>True when <see cref="Active"/> changed.</returns>
    internal bool SyncSetting()
    {
        bool want = _settings.OffscreenBehindHides.Value;
        if (want == Active)
            return false;
        Active = want;
        return true;
    }

    #endregion

    #region Dispatch

    /// <summary>
    /// Camera yaw cone for one dispatch. False (feature disabled for this dispatch) when the projection is unusable, the camera looks
    /// nearly straight up/down, the frustum can contain the vertical, or frustum yaw half-extent + margin reaches 180 degrees.
    /// </summary>
    /// <param name="rotation">The query camera rotation.</param>
    /// <param name="projection">The query projection.</param>
    /// <param name="cone">The flattened forward (x, z), and the cosine and sine of the cone's half-angle.</param>
    /// <param name="bucketScale">Buckets per radian between the cone edge and directly behind.</param>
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
        float half = widest + MarginDegrees * Mathf.Deg2Rad;
        if (!(half < Mathf.PI - .02f))
            return false;
        cone = new Vector4(ax, az, Mathf.Cos(half), Mathf.Sin(half));
        bucketScale = Buckets / (Mathf.PI - half);
        return true;
    }

    /// <summary>
    /// Binds the cone for one main dispatch: enabled while the feature is on and the camera yields a usable cone, disabled (zero enable flag) otherwise.
    /// The caller has already excluded the optic merge and any mode other than D, which bind <see cref="BindDisabled"/>.
    /// </summary>
    /// <param name="cb">The command buffer to record into.</param>
    /// <param name="shader">The visibility compute shader.</param>
    /// <param name="rotation">The query camera rotation.</param>
    /// <param name="projection">The query projection.</param>
    internal void Bind(CommandBuffer cb, ComputeShader shader, Quaternion rotation, Matrix4x4 projection)
    {
        var cone = Vector4.zero;
        float scale = 0, minimum = 0;
        bool on = false;
        if (Active && TryBehindCone(rotation, projection, out cone, out scale))
        {
            // Range-bounded by the entry; only a non-finite value (hot path, per dispatch) must not reach the shader.
            on = true;
            minimum = _settings.OffscreenBehindMinDistanceMetres.Value;
            if (float.IsNaN(minimum) || float.IsInfinity(minimum))
                minimum = SettingDefaults.OffscreenBehindMinDistanceMetres;
        }
        Write(cb, shader, on, cone, scale, minimum);
    }

    /// <summary>Binds the feature disabled: the optic merge, outside mode D, and a dispatch without a query slot.</summary>
    /// <param name="cb">The command buffer to record into.</param>
    /// <param name="shader">The visibility compute shader.</param>
    internal void BindDisabled(CommandBuffer cb, ComputeShader shader) => Write(cb, shader, false, Vector4.zero, 0, 0);

    private static void Write(CommandBuffer cb, ComputeShader shader, bool on, Vector4 cone, float scale, float minimum)
    {
        cb.SetComputeIntParam(shader, EnabledId, on ? 1 : 0);
        cb.SetComputeVectorParam(shader, ConeId, cone);
        cb.SetComputeVectorParam(shader, ParamsId, new Vector4(scale, minimum, 0, 0));
    }

    #endregion

    #region Lanes

    /// <summary>
    /// Recomputes the slot's lane flag, mirrors it into the delta cache and drops the slot from the queue when it stopped being a lane.
    /// Ownership is deliberately NOT part of the lane flag: an owned behind hide must keep reporting its behind-to-margin transition.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="cache">The engine's delta cache; null before the staged allocation creates it, which leaves the lane untouched.</param>
    internal void SyncLane(int slot, VisibilityDeltaCache cache)
    {
        if (cache == null)
            return;
        bool lane = Active && LaneEligible(slot);
        _lane[slot] = lane;
        cache.SetBehind(slot, lane);
        if (!lane && _queued[slot])
            Unlink(slot);
    }

    // Static, registered, valid, not loot/interactive/window/driven.
    private bool LaneEligible(int slot) =>
        !_registry.IsDynamic(slot) && !_registry.IsRetired(slot) && !_registry.IsProxy(slot) && !_registry.IsSky(slot) && !_registry.AttachedToPlayer(slot) &&
        _registry.Renderer(slot) != null && _boxes.Valid(slot) == 1 &&
        _registry.Loot(slot) == null && _registry.Interactive(slot) == null && _registry.Window(slot) == null &&
        _registry.Body(slot) == null && _registry.Animator(slot) == null && _registry.Animation(slot) == null;

    // New behind hides only: unowned by the engine and by the PC gate (startup-retained, uncertain follower).
    private bool Candidate(int slot)
    {
        if (!Active || !_lane[slot] || _ledger.IsOwned(slot) || _registry.IsRetired(slot) || _registry.Renderer(slot) == null || _boxes.Valid(slot) != 1)
            return false;
        return _gate == null || !_gate.Retained.ControlsDetail(_registry.Renderer(slot));
    }

    #endregion

    #region Queue

    /// <summary>
    /// Per changed lane after the ordinary action mapping: queues a far-behind candidate (stamped with the current version and generation) and
    /// drops everything else from the queue.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="state">The lane's current raw state.</param>
    /// <param name="far">Whether the lane is currently held far-behind (reasons 48..55).</param>
    /// <param name="data">The packet being consumed; its reason byte picks the bucket. May be null.</param>
    /// <param name="generation">The current packet generation.</param>
    internal void Observe(int slot, byte state, bool far, uint[] data, int generation)
    {
        if (state == 3 && far && Candidate(slot))
        {
            Enqueue(slot, BucketOf(data, slot, _bucket[slot]), generation);
            return;
        }
        if (_queued[slot])
            Unlink(slot);
    }

    /// <summary>Purges the slot from the queue. Called before the slot's registry version changes.</summary>
    /// <param name="slot">The slot.</param>
    internal void Dequeue(int slot)
    {
        if (_queued[slot])
            Unlink(slot);
    }

    /// <summary>Empties the queue; the per-slot stamps and lane flags stay.</summary>
    internal void Clear()
    {
        for (int b = 0; b < Buckets; b++)
            while (_heads[b] >= 0)
                Unlink(_heads[b]);
    }

    /// <summary>
    /// An entry restored without proof loss (all-restore, age expiry) stays a behind candidate while its lane still reports far-behind. Re-queues it
    /// in its previous bucket.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="cache">The engine's delta cache.</param>
    /// <param name="generation">The current packet generation.</param>
    internal void Requeue(int slot, VisibilityDeltaCache cache, int generation)
    {
        if (cache == null)
            return;
        if (Candidate(slot) && cache.GetRawState(slot) == 3 && cache.IsBehindFar(slot))
            Enqueue(slot, _bucket[slot], generation);
    }

    // Reason bucket of a far lane from the packet being consumed; fallback is the lowest priority.
    private static int BucketOf(uint[] data, int slot, int fallback)
    {
        int raw = -1;
        if (data != null)
        {
            int word = 4 + slot / 4;
            if (word < data.Length)
                raw = (int)((data[word] >> ((slot & 3) * 8)) & 255u);
        }
        if (raw < 0)
            return fallback;
        int reason = raw >> 2;
        return reason >= ReasonFirst && reason < ReasonFirst + Buckets ? reason - ReasonFirst : fallback;
    }

    private void Enqueue(int slot, int bucket, int generation)
    {
        _version[slot] = _registry.Version(slot);
        _generation[slot] = generation;
        if (_queued[slot])
        {
            if (_bucket[slot] == bucket)
                return;
            Unlink(slot);
        }
        _bucket[slot] = (byte)bucket;
        _next[slot] = -1;
        _previous[slot] = _tails[bucket];
        if (_tails[bucket] >= 0)
            _next[_tails[bucket]] = slot;
        else
            _heads[bucket] = slot;
        _tails[bucket] = slot;
        _queued[slot] = true;
        QueuedCount++;
        QueuedTotal++;
        Metrics?.Add(RuntimeMetrics.Counter.BehindQueued);
    }

    private void Unlink(int slot)
    {
        int bucket = _bucket[slot];
        if (_previous[slot] >= 0)
            _next[_previous[slot]] = _next[slot];
        else
            _heads[bucket] = _next[slot];
        if (_next[slot] >= 0)
            _previous[_next[slot]] = _previous[slot];
        else
            _tails[bucket] = _previous[slot];
        _previous[slot] = _next[slot] = -1;
        _queued[slot] = false;
        QueuedCount--;
    }

    private static RuntimeMetrics Metrics => RuntimeMeasurement.Active;

    #endregion

    #region Pump

    /// <summary>Starts a new frame's budget. Called from the engine's once-per-frame suppression budget reset.</summary>
    internal void BeginFrame() => _frameApplied = _frameVisits = 0;

    /// <summary>
    /// Starts one pump: reads the live per-frame budget and restarts the bucket scan at the highest priority. The applied and visit counts carry over
    /// from earlier pumps of the same frame.
    /// </summary>
    internal void BeginPump()
    {
        // The AcceptableValueRange on the entry bounds the setting; no re-clamp here.
        _budget = _settings.OffscreenBehindHidesPerFrame.Value;
        _visitLimit = _budget * VisitsPerHide;
        _cursor = 0;
    }

    /// <summary>
    /// Pops the head of the highest-priority non-empty bucket while both the applied budget and the visit budget remain, charges one visit and
    /// revalidates the slot: still a candidate, version unchanged since enqueue, packet generation unchanged and the latest raw state still far-behind.
    /// A generation mismatch invalidates the delta-cache lane so it reports again from the next packet instead of losing the slot. A valid slot still
    /// needs the caller's geometry validation before <see cref="RecordApplied"/>.
    /// </summary>
    /// <param name="cache">The engine's delta cache.</param>
    /// <param name="generation">The current packet generation.</param>
    /// <param name="slot">The dequeued slot.</param>
    /// <param name="valid">Whether the slot passed the revalidation above.</param>
    /// <returns>False once the queue is empty or a budget is spent.</returns>
    internal bool TryDequeue(VisibilityDeltaCache cache, int generation, out int slot, out bool valid)
    {
        slot = -1;
        valid = false;
        if (_frameApplied >= _budget || _frameVisits >= _visitLimit)
            return false;
        while (_cursor < Buckets && _heads[_cursor] < 0)
            _cursor++;
        if (_cursor >= Buckets)
            return false;
        slot = _heads[_cursor];
        Unlink(slot);
        _frameVisits++;
        valid = StillValid(slot, cache, generation);
        return true;
    }

    // Revalidation immediately before applying.
    private bool StillValid(int slot, VisibilityDeltaCache cache, int generation)
    {
        if (!Candidate(slot) || _registry.Version(slot) != _version[slot])
            return false;
        if (_generation[slot] != generation)
        {
            // Proof of the old packet generation is void; make the lane report again from the next packet instead of losing it.
            cache?.Invalidate(slot);
            return false;
        }
        return cache != null && cache.GetRawState(slot) == 3 && cache.IsBehindFar(slot);
    }

    /// <summary>A behind hide was applied and the slot is owned: charges the frame budget and counts it.</summary>
    internal void RecordApplied()
    {
        _frameApplied++;
        AppliedTotal++;
        Metrics?.Add(RuntimeMetrics.Counter.BehindApplied);
    }

    /// <summary>A drawn uncertain follower was released to the engine ahead of its behind hide.</summary>
    internal void RecordFollowerTakeover() => FollowerTakeovers++;

    #endregion
}
