using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using FuckThisCulling.Diagnostics;
using FuckThisCulling.PerfectCulling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine : IDisposable, IPcGateHoldObserver
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Box
    {
        internal Vector3 center;
        internal uint valid;
        internal Vector3 extent;
        internal uint tag;
    }
    private sealed partial class Entry
    {
        internal MeshRenderer renderer;
        internal Matrix4x4 matrix;
        internal byte kind;
        internal bool pc;
        internal bool proxy;
        internal bool owned;
        internal bool oldForce;
        internal ShadowCastingMode oldShadow;
        internal ShadowCastingMode appliedShadow;
        internal int ownedIndex;
        // This owned hide was applied by FTC writing enabled=false (PC detail with no other enabled writer):
        // removes the renderer from Unity's cull scene, unlike forceRenderingOff.
        internal bool disabledHide;
        internal bool desired;
        internal bool retry;
        internal bool sky;
        internal bool waiting;
        internal bool admitted;
        internal int desiredIndex;
        internal int retryIndex;
        internal int waitingIndex;
        internal int occludedSamples;
        internal bool pending;
        internal int pendingPrevious = -1;
        internal int pendingNext = -1;
        internal int pendingGeneration;
        internal int pendingVersion;
        internal int version = 1;
        internal float nextStatusCheck;
    }
    private sealed partial class Slot
    {
        internal ComputeBuffer buffer;
        internal uint[] data;
        internal Action<AsyncGPUReadbackRequest> callback;
        internal bool busy;
        internal bool ready;
        internal int frame;
        internal int token;
        internal int generation;
        internal Vector3 position;
        internal Quaternion rotation;
        internal Matrix4x4 projection;
        internal Matrix4x4 queryProjection;
        internal bool flipY;
        internal IntPtr packet;
        internal int[] entryVersions;
        internal readonly HashSet<int> invalidatedEntries = new HashSet<int>();
        internal bool coverageRecorded;
        internal bool versionSnapshotValid;
        internal int diagnosticWidth;
        internal int diagnosticHeight;
        internal int diagnosticMask;
    }
    private readonly IEngineHost _host;
    private readonly PluginSettings _settings;
    private readonly Func<Shader> _resolveActorMaskShader;
    private Camera _camera;
    private readonly ComputeShader _shader;
    private readonly PcGeometryGate _pc;
    private readonly List<Entry> _entries = new List<Entry>();
    private readonly List<int> _owned = new List<int>();
    private readonly List<int> _desired = new List<int>();
    private readonly List<int> _retry = new List<int>();
    private readonly List<int> _waiting = new List<int>();
    private readonly List<RenderTexture> _levels = new List<RenderTexture>();
    private readonly Slot[] _slots = new Slot[3];
    private readonly Stopwatch _watch = new Stopwatch();
    private readonly int[] _sourceSize = new int[2];
    private readonly int[] _destSize = new int[2];
    private readonly int[] _fullSize = new int[2];
    private static readonly int[] HizIds = Enumerable.Range(0, 13).Select(i => Shader.PropertyToID("H" + i)).ToArray();
    private static readonly int ReversedId = Shader.PropertyToID("Reversed");
    private static readonly int SourceTokenId = Shader.PropertyToID("SourceToken");
    private static readonly int SourceSizeId = Shader.PropertyToID("SourceSize");
    private static readonly int DestinationSizeId = Shader.PropertyToID("DestinationSize");
    private static readonly int RecordSourceId = Shader.PropertyToID("RecordSource");
    private static readonly int DepthInfoId = Shader.PropertyToID("DepthInfo");
    private static readonly int SourceId = Shader.PropertyToID("Source");
    private static readonly int DestinationId = Shader.PropertyToID("Destination");
    private static readonly int FullSizeId = Shader.PropertyToID("FullSize");
    private static readonly int BoxCountId = Shader.PropertyToID("BoxCount");
    private static readonly int LevelCountId = Shader.PropertyToID("LevelCount");
    private static readonly int TopOriginId = Shader.PropertyToID("TopOrigin");
    private static readonly int VpId = Shader.PropertyToID("VP");
    private static readonly int CameraPositionId = Shader.PropertyToID("CameraPosition");
    private static readonly int NearPlaneId = Shader.PropertyToID("NearPlane");
    private static readonly int DepthBiasId = Shader.PropertyToID("DepthBias");
    private static readonly int RasterVpId = Shader.PropertyToID("RasterVP");
    private static readonly int DepthBiasMaxMetresId = Shader.PropertyToID("DepthBiasMaxMetres");
    private static readonly int DepthProjectionId = Shader.PropertyToID("DepthProjection");
    private static readonly int DetailModeId = Shader.PropertyToID("DetailMode");
    private static readonly int DetailOutputSizeId = Shader.PropertyToID("DetailOutputSize");
    private static readonly int DetailMinDistanceId = Shader.PropertyToID("DetailMinDistance");
    private static readonly int DetailMaxDiameterId = Shader.PropertyToID("DetailMaxDiameter");
    private static readonly int DetailMaxVisibleAreaId = Shader.PropertyToID("DetailMaxVisibleArea");
    private static readonly int DetailBoundsScaleId = Shader.PropertyToID("DetailBoundsScale");
    private static readonly int DetailBoundsPaddingId = Shader.PropertyToID("DetailBoundsPadding");
    private static readonly int FullDepthId = Shader.PropertyToID("FullDepth");
    private static readonly int SmallCullDistanceId = Shader.PropertyToID("SmallCullDistance");
    private static readonly int BoxesId = Shader.PropertyToID("Boxes");
    private static readonly int CompactId = Shader.PropertyToID("Compact");
    private static readonly int PackedWordCountId = Shader.PropertyToID("PackedWordCount");
    private static readonly int DirtyMaskOffsetId = Shader.PropertyToID("DirtyMaskOffset");
    private static readonly int PreviousVisibilityId = Shader.PropertyToID("PreviousVisibility");
    private ComputeBuffer _bounds;
    private ComputeBuffer _info;
    private Box[] _boxes;
    private int[] _applyQueue;
    private GpuTiming _timing;
    private CommandBuffer _renderCommands;
    private VisibilityDeltaCache _deltaCache;
    private int _admissionToken = -1;
    private int _reservedLayerMask, _eligibleLayerMask;
    private bool _reapplyDesired = true;
    private bool _classificationInvalid;
    private bool _reconfirmDesired;
    private bool _holdNewOcclusion;
    // hideAttempts counts hides actually applied this frame (MaxNewHidesPerFrame); queueVisits counts every dequeued entry (MaxHideQueueVisitsPerFrame).
    private int _pendingHead = -1;
    private int _pendingTail = -1;
    private int _pendingCount;
    private int _retryCursor;
    private int _budgetFrame = -1;
    private int _hideAttempts;
    private int _queueVisits;
    private int _statusChecks;
    internal double hideWarmupStartedAt = double.NaN;
    internal bool HideWarmupActive
    {
        get
        {
            double elapsed = Time.realtimeSinceStartupAsDouble - hideWarmupStartedAt;
            return elapsed >= 0 && elapsed < _settings.StartupHideWarmupSeconds.Value;
        }
    }
    private int _width, _height, _words, _mask, _generation = 1, _serial, _lastQuery = -1, _lastConsumed = -1, _auditCursor;
    private int _copyKernel, _reduceKernel, _queryKernel;
    private float _nextAudit;
    private bool _disposed, _invalid, _applied;
    internal readonly int[] Eligible = new int[3];
    internal readonly int[] InFrustum = new int[3];
    internal readonly int[] Suppressed = new int[3];
    internal readonly int[] AlreadyDisabled = new int[3];
    internal long Submitted, Accepted, Rejected, BusyDrops, ReadbackErrors, StateWrites;
    internal long IncrementalPoseResults;
    internal long HideTransitions, RestoreTransitions;
    internal int LastNewHides, LastNewRestores;
    internal long GameplayCallbacks, OtherCallbacks, OtherRestorations, OtherRestoredRenderers;
    internal int ApplyOperations;
    internal int ChangedRenderers, DecodedWords, ExternalRetries;
    internal int PendingAdmissions => _waiting.Count;
    internal int PendingHides => _pendingCount;
    internal int ExternalDisabledChecks;
    internal int EffectiveConfirmationQueries, NativeJitterCycleFrames;
    private bool _confirmationObserved;
    private bool _depthMapping;
    internal double DecodeMs, ApplyMs, OtherRestoreMs;
    internal string OtherCameraName = "none";
    private Camera _lastOtherCamera;
    private Camera _diagnosticRestoringCamera;
    private int _diagnosticLines;
    private bool _diagnosticInactive;
    private string _diagnosticStaleReason;
    private bool DiagnosticAvailable => _diagnosticLines < 64;
    private void ReportDiagnostic(string message)
    {
        if (!DiagnosticAvailable)
            return;
        _diagnosticLines++;
        // Diagnostics bypass the overlay notice and must never break a restore path. EFT disables
        // UnityEngine.Debug logging, so write through the plugin's BepInEx log source.
        try
        {
            _host.Diagnostic("Hi-Z diag: " + message + " opticLive=" + _opticLive + " frame=" + Time.frameCount + DisabledLodStatus);
        }
        catch
        {
        }
    }
    internal int ResultAge;
    internal int PayloadBytes;
    internal string Rejection = "none";
    internal long ClassificationResets;
    internal float SourceTranslation, SourceRotation, SourceProjectionDelta;
    internal double PrepareMs, ConsumeMs, RegistrationMs, CallbackMs;
    internal double DiscoveryMs, CoverageInitMs, BoundsInitMs, ShadowInitMs, AuditInitMs, GpuInitMs;
    private bool _preparing, _committed;
    internal double ReconcileSeedMs, ShadowFinalizeMs, CommitMs;
    internal double HiZMs => Frozen ? 0 : _timing == null ? double.NaN : _timing.HiZ;
    internal double QueryMs => Frozen ? 0 : _timing == null ? double.NaN : _timing.Query;
    internal int TimingDrops => _timing == null ? 0 : _timing.Drops;
    internal int TimingInvalid => _timing == null ? 0 : _timing.Invalid;
    internal bool Invalid => _invalid;
    internal bool CameraLayoutInvalid => _invalid && Rejection == "camera layout";
    internal bool Frozen { get; private set; }
    internal int FrozenFrame { get; private set; }
    internal int FrozenToken { get; private set; }
    internal int Count => _entries.Count;
    private bool EffectiveDebugVisible => _host.DebugVisible;
    internal bool PreparedCameraMatches(Camera gameplay) => gameplay != null && gameplay == _camera &&
        gameplay.pixelWidth == _width && gameplay.pixelHeight == _height && gameplay.cullingMask == _mask;
    internal bool PreparedCameraObjectMatches(Camera gameplay) => gameplay != null && gameplay == _camera;
    internal bool PreparationCameraAvailable => _camera != null;
    private Queue<int> _handoffDirtyEntries;
    private void MarkHandoffDirty(int index)
    {
        if (_entries[index].handoffDirty)
            return;
        _entries[index].handoffDirty = true;
        if (_handoffDirtyEntries == null)
            _handoffDirtyEntries = new Queue<int>();
        _handoffDirtyEntries.Enqueue(index);
    }
    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    internal VisibilityEngine(IEngineHost host, PluginSettings settings, Func<Shader> resolveActorMaskShader, Camera gameplay, ComputeShader compute, PcGeometryGate gate)
        : this(host, settings, resolveActorMaskShader, gameplay, compute, gate, null)
    {
    }
    internal VisibilityEngine(IEngineHost host, PluginSettings settings, Func<Shader> resolveActorMaskShader, Camera gameplay, ComputeShader compute, PcGeometryGate gate, StartupPreparation preparation)
        : this(host, settings, resolveActorMaskShader, gameplay, compute, gate, true)
    {
        try
        {
            var work = PrepareRuntime(preparation);
            while (work.MoveNext())
            { }
            CommitPrepared(null);
            preparation?.Cancel();
        }
        catch
        {
            preparation?.Cancel();
            Dispose();
            throw;
        }
    }
    internal VisibilityEngine(IEngineHost host, PluginSettings settings, Func<Shader> resolveActorMaskShader, Camera gameplay, ComputeShader compute, PcGeometryGate gate, bool defer)
    {
        _host = host;
        _settings = settings;
        _resolveActorMaskShader = resolveActorMaskShader;
        _camera = gameplay;
        _shader = compute;
        _pc = gate;
        _depthMapping = _settings.FlipDepthY.Value;
        _disableLods = _settings.DisableHiddenLodGroups.Value;
        _preparing = true;
        _shadowTopologyPreparing = true;
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            throw new InvalidOperationException("D3D11 compute and async GPU readback required");
        if (_camera == null || _camera.orthographic || _camera.actualRenderingPath != RenderingPath.DeferredShading)
            throw new InvalidOperationException("Perspective deferred FPS camera required");
        // Bind only after validation: a throwing constructor leaves no instance to Dispose, so hooks bound earlier would dangle.
        BindPcDetailHooks();
        _width = _camera.pixelWidth;
        _height = _camera.pixelHeight;
        _mask = _camera.cullingMask;
    }
    internal System.Collections.IEnumerator PrepareRuntime(StartupPreparation preparation)
    {
        _watch.Restart();
        preparation?.SetPhase("Ambient");
        var ambients = Resources.FindObjectsOfTypeAll<AmbientLight>();
        yield return null;
        foreach (var ambient in ambients)
        {
            if (PcGeometryGate.SceneObject(ambient))
                _reservedLayerMask |= ambient.CullingMask;
            yield return null;
        }
        preparation?.SetPhase("Candidates");
        if (preparation != null)
        {
            var consume = preparation.ConsumeSteps(this);
            while (consume.MoveNext())
                yield return null;
        }
        else
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (StartupPreparation.LocationScene(scene))
                    foreach (var root in scene.GetRootGameObjects())
                    {
                        Walk(root.transform, false);
                        yield return null;
                    }
            }
        DiscoveryMs = _watch.Elapsed.TotalMilliseconds;
        double phase = DiscoveryMs;
        preparation?.SetPhase("Coverage");
        var coverage = InitializeCoverageSteps(preparation != null);
        while (coverage.MoveNext())
            yield return null;
        CoverageInitMs = _watch.Elapsed.TotalMilliseconds - phase;
        phase = _watch.Elapsed.TotalMilliseconds;
        CaptureShadowPolicy();
        if (_entries.Count == 0)
            throw new InvalidOperationException("No loaded map renderer registry; wait for raid start");
        preparation?.SetPhase("Storage");
        int capacity = _entries.Count + _settings.DynamicReserve.Value;
        _boxes = new Box[capacity];
        yield return null;
        _boxAxes = new BoxAxes[capacity];
        yield return null;
        _applyQueue = new int[capacity];
        yield return null;
        _deltaCache = new VisibilityDeltaCache(capacity);
        yield return null;
        _desired.Capacity = _retry.Capacity = _waiting.Capacity = _owned.Capacity = capacity;
        _pc.ReserveHandoffRenderers(_entries.Count, _siblingShadowProxies?.Count ?? 0);
        yield return null;
        BoundsInitMs = _watch.Elapsed.TotalMilliseconds - phase;
        phase = _watch.Elapsed.TotalMilliseconds;
        preparation?.SetPhase("ShadowTopology");
        yield return null; // Publish even an empty shadow topology as a cancellable phase.
        var shadows = PrepareShadowLods();
        while (shadows.MoveNext())
            yield return null;
        ShadowInitMs = _watch.Elapsed.TotalMilliseconds - phase;
        phase = _watch.Elapsed.TotalMilliseconds;
        preparation?.SetPhase("Audit");
        InitializeAuditLanes();
        yield return null;
        AuditInitMs = _watch.Elapsed.TotalMilliseconds - phase;
        phase = _watch.Elapsed.TotalMilliseconds;
        preparation?.SetPhase("GPU");
        _bounds = new ComputeBuffer(capacity, 32);
        yield return null;
        _axesBounds = new ComputeBuffer(capacity, 48);
        yield return null;
        EnsureHeldMask();
        yield return null;
        _info = new ComputeBuffer(4, 4);
        yield return null;
        _compactWords = 4 + (capacity + 3) / 4;
        _dirtyMaskWords = ((_compactWords - 4) + 31) / 32;
        _words = _compactWords + 1 + _dirtyMaskWords;
        PayloadBytes = _words * 4;
        _changeKernel = _shader.FindKernel("MarkChangedWords");
        _previousVisibility = new ComputeBuffer(_compactWords - 3, 4);
        _previousVisibility.SetData(new uint[_compactWords - 3]);
        yield return null;
        for (int i = 0; i < _slots.Length; i++)
        {
            var slot = new Slot();
            _slots[i] = slot;
            slot.buffer = new ComputeBuffer(_words, 4);
            slot.data = new uint[_words];
            slot.buffer.SetData(slot.data);
            slot.packet = Marshal.AllocHGlobal(8);
            slot.callback = r => Read(slot, r);
            yield return null;
        }
        var hierarchy = PrepareCameraHierarchySteps();
        while (hierarchy.MoveNext())
            yield return null;
        if (_levels.Count > 13)
            throw new InvalidOperationException("Viewport exceeds hierarchy capacity");
        _copyKernel = _shader.FindKernel("CopyDepth");
        _reduceKernel = _shader.FindKernel("ReduceDepth");
        _queryKernel = _shader.FindKernel("TestCompact");
        yield return null;
        if (_settings.GpuTimers.Value)
            try
            {
                _timing = new GpuTiming(ModPaths.PluginDir, _levels[0]);
            }
            catch (Exception ex)
            {
                Log.WarningOnce("GpuTiming", "GPU timing unavailable: " + ex.Message);
            }
        _renderCommands = new CommandBuffer { name = "Tarkov HiZ compact" };
        GpuInitMs = _watch.Elapsed.TotalMilliseconds - phase;
        RegistrationMs = _watch.Elapsed.TotalMilliseconds;
    }
    private System.Collections.IEnumerator PrepareCameraHierarchySteps()
    {
        int w = _width, h = _height;
        do
        {
            w = (w + 1) / 2;
            h = (h + 1) / 2;
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
            {
                name = "FuckThisCulling",
                enableRandomWrite = true,
                filterMode = FilterMode.Point
            };
            _levels.Add(rt);
            if (!rt.Create())
                throw new InvalidOperationException("HiZ allocation failed");
            yield return null;
        } while (w > 1 || h > 1);
    }
    internal System.Collections.IEnumerator RefreshPreparedCameraSteps(Camera gameplay)
    {
        if (gameplay == null || gameplay.orthographic || gameplay.actualRenderingPath != RenderingPath.DeferredShading)
            throw new InvalidOperationException("Perspective deferred FPS camera required");
        // Registry, bounds buffers and ownership survive a camera replacement.
        bool active = !_preparing;
        if (active)
        {
            RestoreAll();
            DiscardPendingResults();
            if (_slots.Any(slot => slot != null && slot.busy))
                AsyncGPUReadback.WaitAllRequests();
            if (_camera != null && _renderCommands != null)
                _camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _renderCommands);
        }
        // Loading/handoff has never dispatched queries or attached camera commands.
        _camera = gameplay;
        _width = gameplay.pixelWidth;
        _height = gameplay.pixelHeight;
        _mask = gameplay.cullingMask;
        ResetActorMaskForCamera();
        _detailOutputSize = DetailDisplaySize();
        foreach (var rt in _levels)
        {
            rt.Release();
            UnityEngine.Object.Destroy(rt);
        }
        _levels.Clear();
        _timing?.Dispose();
        _timing = null;
        _renderCommands?.Clear();
        var work = PrepareCameraHierarchySteps();
        while (work.MoveNext())
            yield return null;
        if (_levels.Count > 13)
            throw new InvalidOperationException("Viewport exceeds hierarchy capacity");
        if (_settings.GpuTimers.Value)
            try
            {
                _timing = new GpuTiming(ModPaths.PluginDir, _levels[0]);
            }
            catch (Exception ex)
            {
                Log.WarningOnce("GpuTiming", "GPU timing unavailable: " + ex.Message);
            }
        if (active)
        {
            _invalid = false;
            ResetClassification();
            for (int i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (entry.retired)
                    continue;
                if (_boxes[i].valid == 1)
                    Eligible[entry.kind]--;
                _boxes[i] = MakeBox(entry, entry.rawBounds);
                if (_boxes[i].valid == 1)
                    Eligible[entry.kind]++;
                MarkBoundsDirty(i);
                yield return null;
            }
            AttachCameraCommands();
        }
    }
    internal System.Collections.IEnumerator AbsorbPreparedMutationsSteps(CoverageLifecycle hooks)
    {
        var owners = new List<Component>(hooks.ChangedOwners);
        var renderers = new List<MeshRenderer>(hooks.ChangedRenderers);
        hooks.ChangedOwners.Clear();
        hooks.ChangedRenderers.Clear();
        foreach (var renderer in renderers)
        {
            if (!ReferenceEquals(renderer, null) && _rendererIndex.TryGetValue(renderer, out int index))
            {
                MarkHandoffDirty(index);
                hooks.RevalidatedEntries++;
            }
            yield return null;
        }
        foreach (var owner in owners)
        {
            if (owner == null)
            {
                yield return null;
                continue;
            }
            if (hooks.Retiring(owner))
            {
                BeforeOwnerMutation(owner, true);
                yield return null;
                continue;
            }
            // Keep a resumable local walk: newly spawned loot need not have existed
            // in the original map/loot snapshot. Never traverse player equipment.
            if (PcGeometryGate.SceneObject(owner) && owner.GetComponentInParent<EFT.Player>(true) == null)
            {
                var additions = new StartupPreparation();
                try
                {
                    additions.AddRoot(owner.transform, false);
                    while (!additions.Complete)
                    {
                        additions.Advance(0);
                        yield return null;
                    }
                    var consume = additions.ConsumeSteps(this);
                    while (consume.MoveNext())
                        yield return null;
                }
                finally
                {
                    additions.Cancel();
                }
            }
            // Mutations arriving after this finite snapshot are serviced by the
            // existing active owner queue, not a startup quiescence requirement.
            AfterOwnerMutation(owner, true);
            yield return null;
        }
    }
    internal System.Collections.IEnumerator RefreshPcMembershipSteps()
    {
        _shadowTopologyPreparing = true;
        if (_committed)
            RestoreAll();
        ResetDisabledLodShadowStates();
        _preparedShadowStates?.Clear();
        _shadowRendererGroups = null;
        _siblingShadowGroups = null;
        _siblingRootShadowGroup = null;
        ShadowLodGroups = ShadowLodsSuppressed = SiblingShadowGroups = SiblingShadowSuppressed = 0;
        foreach (var entry in _entries)
        {
            entry.shadowGroups = null;
            entry.shadowPreservedSize = false;
            yield return null;
        }
        foreach (var renderer in _pc.Owned)
        {
            if (renderer is MeshRenderer mesh && mesh != null && !_scanSeen.Contains(mesh) && mesh.GetComponentInParent<EFT.Player>(true) == null)
            {
                var filter = mesh.GetComponent<MeshFilter>();
                var materials = mesh.sharedMaterials;
                if (filter != null && filter.sharedMesh != null && ValidMaterials(materials) && mesh.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
                    AddCandidate(mesh, filter, materials);
            }
            yield return null;
        }
        for (int i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            bool ownedNow = _pc.Owned.Contains(entry.renderer);
            bool proxyNow = _pc.Proxies.Contains(entry.renderer);
            if (entry.pc != ownedNow || entry.proxy != proxyNow)
            {
                entry.pc = ownedNow;
                entry.proxy = proxyNow;
                MarkHandoffDirty(i);
                if (_committed)
                {
                    InvalidateEntry(i);
                    if (_boxes[i].valid == 1)
                        Eligible[entry.kind]--;
                    _boxes[i] = MakeBox(entry, entry.rawBounds);
                    if (_boxes[i].valid == 1)
                        Eligible[entry.kind]++;
                    MarkBoundsDirty(i);
                }
            }
            yield return null;
        }
        var work = PrepareShadowLods();
        while (work.MoveNext())
            yield return null;
    }
    internal void CommitPrepared(CoverageLifecycle hooks)
    {
        try
        {
            if (_camera == null || _camera.orthographic || _camera.actualRenderingPath != RenderingPath.DeferredShading ||
                _camera.pixelWidth != _width || _camera.pixelHeight != _height || _camera.cullingMask != _mask)
                throw new InvalidOperationException("Prepared gameplay camera layout changed");
            _committed = true; // Roll back even a failure halfway through seeding/attachment.
            var clock = Stopwatch.StartNew();
            ReconcileSeed();
            ReconcileSeedMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            ShadowFinalize();
            ShadowFinalizeMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            Commit(hooks);
            _host.Report($"Registered {_entries.Count} candidates; eligible mesh/tree/pane={Eligible[0]}/{Eligible[1]}/{Eligible[2]}; prepared registration {RegistrationMs:F1} ms, payload {PayloadBytes} B");
            CommitMs = clock.Elapsed.TotalMilliseconds;
        }
        catch
        {
            Dispose();
            throw;
        }
    }
    internal void BeginPreparedHandoff(CoverageLifecycle hooks)
    {
        _committed = true; // Partial seeding owns flags and must be synchronously disposable.
        if (hooks != null)
        {
            _coverageLifecycle = hooks;
            hooks.AttachHandoff(BeforeHandoffMutation, AfterHandoffMutation, Fail);
        }
    }
    private void BeforeHandoffMutation(Component owner, bool retire)
    {
        if (_disposed || ReferenceEquals(owner, null))
            return;
        foreach (int index in OwnerIndices(owner))
            MarkHandoffDirty(index);
        BeforeOwnerMutation(owner, retire);
    }
    private void AfterHandoffMutation(Component owner, bool initialized)
    {
        if (_disposed || owner == null)
            return;
        // Init/reparent can adopt already tracked renderers after its prefix.
        foreach (int index in OwnerIndices(owner))
        {
            MarkHandoffDirty(index);
            InvalidateEntry(index);
        }
        AfterOwnerMutation(owner, initialized);
    }
    internal System.Collections.IEnumerator SnapshotRendererSteps()
    {
        foreach (var entry in _entries)
        {
            _pc.CaptureRendererBaseline(entry.renderer);
            yield return null;
        }
        if (_preparedShadowStates != null)
            foreach (var state in _preparedShadowStates)
            {
                _pc.CaptureRendererBaseline(state.renderer);
                state.handoffBaselineCaptured = true;
                state.handoffEligible = state.renderer != null && state.renderer.enabled && !state.renderer.forceRenderingOff;
                yield return null;
            }
    }
    private void ReconcileSeed()
    {
        var work = ReconcileSeedSteps(false);
        while (work.MoveNext())
        { }
        work = ReconcileSeedSteps(true);
        while (work.MoveNext())
        { }
        // Match the sliced path: only after late claims drain do omissions become retained.
        _pc.RestoreUnclaimedStartupVisibility();
    }
    internal System.Collections.IEnumerator ReconcileSeedSteps(bool dirtyOnly)
    {
        _shadowTopologyPreparing = true;
        _nativeGlassActive = WindowsManager.Instance != null && WindowsManager.Instance.isActiveAndEnabled;
        CaptureShadowPolicy();
        if (dirtyOnly)
        {
            int remaining = _handoffDirtyEntries?.Count ?? 0;
            while (remaining-- > 0)
            {
                int index = _handoffDirtyEntries.Dequeue();
                if (_entries[index].handoffDirty)
                    ReconcileSeedEntry(index);
                yield return null;
            }
        }
        else
            for (int i = 0; i < _entries.Count; i++)
            {
                ReconcileSeedEntry(i);
                yield return null;
            }
    }
    private void ReconcileSeedEntry(int i)
    {
        var e = _entries[i];
        bool changed = e.handoffDirty;
        e.handoffDirty = false;
        if (e.retired)
            return;
        if (e.renderer == null || e.filter == null || e.filter.sharedMesh == null)
        {
            RetireEntry(i);
            return;
        }
        if (e.handoffSeeded)
        {
            InvalidateEntry(i);
            if (_boxes[i].valid == 1)
                Eligible[e.kind]--;
        }
        e.pc = _pc.Owned.Contains(e.renderer);
        e.proxy = _pc.Proxies.Contains(e.renderer);
        var matrix = e.renderer.localToWorldMatrix;
        var parent = e.transform.parent;
        var mesh = e.filter.sharedMesh;
        var local = e.renderer.localBounds;
        bool staticBatched = e.renderer.isPartOfStaticBatch;
        bool ownersChanged = changed || NeedsOwnerRevalidation(e);
        if (ownersChanged)
        {
            bool wasDynamic = e.dynamic;
            DetachShadowGroups(e);
            RebindOwners(i);
            ClassifyOwners(e);
            e.parent = parent;
            if (e.dynamic && !wasDynamic)
            {
                e.dynamicIndex = _dynamicEntries.Count;
                _dynamicEntries.Add(i);
            }
            else if (!e.dynamic && wasDynamic)
            {
                int tail = _dynamicEntries[_dynamicEntries.Count - 1];
                _dynamicEntries[e.dynamicIndex] = tail;
                _entries[tail].dynamicIndex = e.dynamicIndex;
                _dynamicEntries.RemoveAt(_dynamicEntries.Count - 1);
            }
            e.attachedToPlayer = e.renderer.GetComponentInParent<EFT.Player>(true) != null;
            AttachShadowGroups(e);
            SyncCoverageAudit(i);
        }
        if (e.dynamic || ownersChanged || parent != e.parent || matrix != e.matrix || mesh != e.mesh || _orientedBounds && (!local.Equals(e.localBounds) || staticBatched != e.staticBatched))
        {
            UpdateShadowBounds(i, e.renderer.bounds, local, staticBatched);
            e.matrix = matrix;
            e.parent = parent;
            e.mesh = mesh;
        }
        e.startupCandidate = _pc.HasStartupHidden(e.renderer) || _pc.Retained.HasRetainedHidden(e.renderer);
        _boxes[i] = MakeBox(e, e.rawBounds);
        e.lastState = 3;
        if (mesh == null)
            _boxes[i].valid = 0;
        _deltaCache.Configure(i, e.kind, _boxes[i].valid == 1);
        SyncPcFollow(i);
        if (_boxes[i].valid == 1)
        {
            Eligible[e.kind]++;
            _eligibleLayerMask |= 1 << e.gameObject.layer;
        }
        SeedStartupVisibility(i);
        SyncAuditLane(i);
        e.handoffSeeded = true;
    }
    private void ShadowFinalize()
    {
        FinalizePreparedShadows();
    }
    internal System.Collections.IEnumerator ShadowFinalizeSteps() => FinalizePreparedShadowSteps();
    internal void CommitHandoff(CoverageLifecycle hooks)
    {
        if (!PreparedCameraMatches(_camera) || _camera.orthographic || _camera.actualRenderingPath != RenderingPath.DeferredShading)
            throw new InvalidOperationException("Prepared gameplay camera layout changed");
        DiscardPendingResults(); // Fresh query/camera generation; loading depth has never been attached.
        Commit(hooks);
        _host.Report($"Registered {_entries.Count} candidates; eligible mesh/tree/pane={Eligible[0]}/{Eligible[1]}/{Eligible[2]}; prepared registration {RegistrationMs:F1} ms, payload {PayloadBytes} B");
    }
    private void Commit(CoverageLifecycle hooks)
    {
        _depthMapping = _settings.FlipDepthY.Value;
        _deltaCache.EnableActionFiltering();
        _classificationCacheReady = true;
        _deltaCache.PrimeOutside();
        _bounds.SetData(_boxes);
        for (int i = 0; i < _entries.Count; i++)
            _boxAxes[i] = _entries[i].axes;
        _axesBounds.SetData(_boxAxes);
        if (hooks != null)
        {
            _coverageLifecycle = hooks;
            hooks.Attach(BeforeOwnerMutation, AfterOwnerMutation, Fail);
        }
        else if (_coverageLifecycle == null)
            _coverageLifecycle = new CoverageLifecycle(BeforeOwnerMutation, AfterOwnerMutation, Fail);
        AttachCameraCommands();
        Camera.onPreCull += PreCull;
        Camera.onPreRender += PreRender;
        Camera.onPostRender += PostRender;
        _preparing = false;
        AttachAuditPopulation(Metrics);
        hideWarmupStartedAt = Time.realtimeSinceStartupAsDouble;
    }
    private void AttachCameraCommands()
    {
        var original = _camera.GetCommandBuffers(CameraEvent.BeforeReflections);
        bool attached = false;
        try
        {
            foreach (var cb in original)
                _camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, cb);
            _camera.AddCommandBuffer(CameraEvent.BeforeReflections, _renderCommands);
            foreach (var cb in original)
                _camera.AddCommandBuffer(CameraEvent.BeforeReflections, cb);
            attached = true;
        }
        finally
        {
            if (!attached && _camera != null)
            {
                _camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _renderCommands);
                foreach (var cb in original)
                    _camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, cb);
                foreach (var cb in original)
                    _camera.AddCommandBuffer(CameraEvent.BeforeReflections, cb);
            }
        }
    }
    private static bool Glass(Material m) =>
        m != null && m.shader != null &&
        (m.shader.name == "Global Fog/Transparent Reflective Specular" ||
            (m.shader.name == "FogSix/Glass/Transparent Reflective Specular" && m.HasProperty("_FogSixGlass")));
    private void Walk(Transform t, bool blocked)
    {
        var preparation = new StartupPreparation();
        preparation.AddRoot(t, blocked);
        while (!preparation.Complete)
            preparation.Advance(double.MaxValue);
        ConsumePrepared(preparation);
    }
    private bool EligibleNow(Entry e)
    {
        var reason = EligibilityReason(e, true);
        _auditStudy?.Policy(e, reason);
        return reason == AuditReason.Eligible;
    }
    private AuditReason EligibilityReason(Entry e, bool count)
    {
        var metrics = count ? Metrics : null;
        if (e.retired)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityRetired);
            return AuditReason.Retired;
        }
        if (e.renderer == null)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityMissingRenderer);
            return AuditReason.MissingRenderer;
        }
        if (e.proxy)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityProxy);
            return AuditReason.Proxy;
        }
        if (e.sky)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilitySky);
            return AuditReason.Sky;
        }
        var coverage = CoverageReason(e, count);
        if (coverage != AuditReason.Eligible)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityCoverage);
            return coverage;
        }
        var gameObject = e.gameObject ?? e.renderer.gameObject;
        if (!gameObject.activeInHierarchy)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityInactive);
            return AuditReason.Inactive;
        }
        int layer = 1 << gameObject.layer;
        if ((_mask & layer) == 0 || (_reservedLayerMask & layer) != 0)
        {
            metrics?.Add(RuntimeMetrics.Counter.EligibilityLayer);
            return AuditReason.Layer;
        }
        bool eligible = (_preparing || _host.Mode == TestMode.D) && (e.kind != 2 || _settings.IncludePanes.Value);
        metrics?.Add(eligible ? RuntimeMetrics.Counter.EligibilityAccepted : RuntimeMetrics.Counter.EligibilityPolicy);
        return eligible ? AuditReason.Eligible : AuditReason.Policy;
    }
    private void Restore(int index)
    {
        var e = _entries[index];
        if (!e.owned)
            return;
        if (e.behindHide)
            EndBehindHide(index, e);
        DisabledLodOwned(index, false);
        var r = e.renderer;
        if (r != null)
        {
            RestoreStartupFlags(e, r);
            // Relinquish a property if another owner has changed it in the meantime.
            if (r.shadowCastingMode == e.appliedShadow && e.appliedShadow != e.oldShadow)
            {
                r.shadowCastingMode = e.oldShadow;
                NativeWriteTrace.Record(r, NativeWriteTrace.ShadowCastingMode, (int)e.oldShadow);
                StateWrites++;
            }
            // A disabled hide never wrote forceRenderingOff; undo only our own enabled=false, relinquish if someone re-enabled it.
            if (e.disabledHide)
            {
                if (!r.enabled)
                {
                    r.enabled = true;
                    NativeWriteTrace.Record(r, NativeWriteTrace.RendererEnabled, 1);
                    StateWrites++;
                }
            }
            else if (!e.oldForce && r.forceRenderingOff && e.appliedShadow == e.oldShadow)
            {
                r.forceRenderingOff = false;
                NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 0);
                StateWrites++;
            }
        }
        e.disabledHide = false;
        e.owned = false;
        SyncHeldBit(index);
        _auditStudy?.Change(e, 6);
        ShadowOwnershipChanged(e, false);
        if (_deltaCache != null && _deltaCache.GetRawState(index) == 3)
            e.admitted = false;
        _deltaCache?.SetOwned(index, false);
        Suppressed[e.kind]--;
        RestoreTransitions++;
        int tail = _owned[_owned.Count - 1];
        _owned[e.ownedIndex] = tail;
        _entries[tail].ownedIndex = e.ownedIndex;
        _owned.RemoveAt(_owned.Count - 1);
        SyncAuditLane(index);
    }
    private void DiscardPendingResults()
    {
        DiscardPacketGeneration(true);
    }
    private void DiscardPacketGeneration(bool resetClassification)
    {
        _lastDecodedToken = -1;
        _generation++;
        _classificationInvalid |= resetClassification;
        foreach (var slot in _slots)
            if (slot != null)
                slot.ready = false;
        _retained = null;
        _lastConsumed = -1;
        _applied = false;
        _renderCommands?.Clear();
    }
    internal string ToggleFreeze()
    {
        if (Frozen)
        {
            Frozen = false;
            DiscardPacketGeneration(false);
            ClearPendingHides();
            _reapplyDesired = true;
            Rejection = "awaiting fresh result";
            return "Hi-Z resumed; holding visibility while waiting for a fresh result";
        }
        if (_disposed || _invalid || !_applied || _retained == null)
            return "Freeze needs an applied Hi-Z result; enable Hi-Z culling and let it run at a stable view first";
        // Hold actual current flags, not a future in-flight GPU result. Packets
        // and buffers remain alive until their existing readbacks retire.
        FrozenFrame = _retained.frame;
        FrozenToken = _retained.token;
        Frozen = true;
        DiscardPacketGeneration(false);
        ClearPendingHides();
        PrepareMs = ConsumeMs = CallbackMs = DecodeMs = ApplyMs = 0;
        ApplyOperations = LastNewHides = LastNewRestores = ChangedRenderers = DecodedWords = ExternalRetries = 0;
        ClearConsumerPhases();
        Rejection = "frozen snapshot";
        return $"Hi-Z FROZEN at query {FrozenToken}, frame {FrozenFrame}; move freely to inspect. Use the Controls freeze button to resume, or turn off Enable HiZ culling to restore vanilla";
    }
    internal void RestoreAll()
    {
        ReleaseAllDisabledLods(true);
        if (Frozen)
        {
            Frozen = false;
            DiscardPendingResults();
        }
        _applied = false;
        _reapplyDesired = true;
        _expiredRequeue?.Clear();
        ClearPendingHides();
        while (_owned.Count > 0)
        {
            int index = _owned[_owned.Count - 1];
            bool behind = _entries[index].behindHide;
            Restore(index);
            if (behind)
            {
                BehindRequeue(index);
                if (!_entries[index].behindQueued)
                    BehindHandBack(index);
            }
        }
        RestoreSiblingShadowProxies();
        RequeueRestoredDisabledLods();
    }
    private void ResetClassification()
    {
        ClassificationResets++;
        _classificationInvalid = false;
        _reconfirmDesired = false;
        _deltaCache?.Reset();
        ClearPendingHides();
        ClearBehindQueue();
        _admissionToken = -1;
        foreach (int index in _desired)
        {
            var e = _entries[index];
            e.desired = e.admitted = false;
            SyncHeldBit(index);
            e.occludedSamples = 0;
            SyncAuditLane(index);
        }
        foreach (int index in _retry)
        {
            _entries[index].retry = false;
            SyncAuditLane(index);
        }
        foreach (int index in _waiting)
        {
            _entries[index].waiting = false;
            SyncAuditLane(index);
        }
        _desired.Clear();
        _retry.Clear();
        _waiting.Clear();
        ResetConfirmationQueue();
        Array.Clear(InFrustum, 0, 3);
        Array.Clear(AlreadyDisabled, 0, 3);
        foreach (var e in _entries)
            e.lastState = 255;
        _reapplyDesired = true;
        _expiredRequeue?.Clear();
        _retryCursor = 0;
    }
    private void AddDesired(int index)
    {
        var e = _entries[index];
        if (e.desired)
            return;
        e.desired = true;
        SyncHeldBit(index);
        e.desiredIndex = _desired.Count;
        _desired.Add(index);
        SyncAuditLane(index);
    }
    private void RemoveDesired(int index)
    {
        var e = _entries[index];
        if (!e.desired)
            return;
        int tail = _desired[_desired.Count - 1];
        _desired[e.desiredIndex] = tail;
        _entries[tail].desiredIndex = e.desiredIndex;
        _desired.RemoveAt(_desired.Count - 1);
        e.desired = false;
        SyncHeldBit(index);
        SyncAuditLane(index);
    }
    private void AddRetry(int index)
    {
        var e = _entries[index];
        if (e.retry)
            return;
        e.retry = true;
        e.retryIndex = _retry.Count;
        e.nextStatusCheck = Time.unscaledTime + .25f;
        _retry.Add(index);
        AlreadyDisabled[e.kind]++;
        SyncAuditLane(index);
    }
    private void RemoveRetry(int index)
    {
        var e = _entries[index];
        if (!e.retry)
            return;
        int tail = _retry[_retry.Count - 1];
        _retry[e.retryIndex] = tail;
        _entries[tail].retryIndex = e.retryIndex;
        _retry.RemoveAt(_retry.Count - 1);
        e.retry = false;
        AlreadyDisabled[e.kind]--;
        SyncAuditLane(index);
    }
    private void ApplyHide(int index)
    {
        Hide(index);
        if (_entries[index].owned)
            RemoveRetry(index);
        else
            AddRetry(index);
    }
    private void QueueHide(int index)
    {
        var e = _entries[index];
        if (e.pending || e.owned || e.retry || !e.desired || !e.admitted)
            return;
        if (_deltaCache != null && _deltaCache.GetRawState(index) == 3)
            return;
        e.pending = true;
        e.pendingGeneration = _generation;
        e.pendingVersion = e.version;
        var metrics = Metrics;
        if (metrics != null)
        {
            e.metricSession = metrics.Id;
            e.metricEnqueueFrame = metrics.CurrentFrame;
            metrics.Add(RuntimeMetrics.Counter.HideQueued);
        }
        e.pendingPrevious = _pendingTail;
        e.pendingNext = -1;
        if (_pendingTail >= 0)
            _entries[_pendingTail].pendingNext = index;
        else
            _pendingHead = index;
        _pendingTail = index;
        _pendingCount++;
        SyncAuditLane(index);
    }
    private void CancelHide(int index, bool dequeued = false)
    {
        var e = _entries[index];
        if (!e.pending)
            return;
        Metrics?.Add(dequeued ? RuntimeMetrics.Counter.HideDequeued : RuntimeMetrics.Counter.HideCancelled);
        if (e.pendingPrevious >= 0)
            _entries[e.pendingPrevious].pendingNext = e.pendingNext;
        else
            _pendingHead = e.pendingNext;
        if (e.pendingNext >= 0)
            _entries[e.pendingNext].pendingPrevious = e.pendingPrevious;
        else
            _pendingTail = e.pendingPrevious;
        e.pending = false;
        e.pendingPrevious = e.pendingNext = -1;
        _pendingCount--;
        SyncAuditLane(index);
    }
    private void ClearPendingHides()
    {
        while (_pendingCount > 0)
            CancelHide(_pendingHead);
        _pendingHead = _pendingTail = -1;
    }
    private void PumpSuppression(bool debugVisible)
    {
        if (!debugVisible && !_holdNewOcclusion)
            DrainTimedConfirmations();
        ApplyTimedSuppression(debugVisible);
    }
    private void PumpSuppressionOnly(bool debugVisible)
    {
        if (debugVisible)
        {
            RestoreAllMeasured();
            return;
        }
        if (_holdNewOcclusion)
            return;
        if (_reapplyDesired)
        {
            Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeuePasses);
            Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeueVisits, _desired.Count);
            foreach (int index in _desired)
                QueueHide(index);
            _reapplyDesired = false;
            _expiredRequeue?.Clear();
        }
        else if (_expiredRequeue != null && _expiredRequeue.Count > 0)
        {
            // Age expiry re-queues only what it restored; QueueHide revalidates desire/admission.
            Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeuePasses);
            Metrics?.Add(RuntimeMetrics.Counter.DesiredRequeueVisits, _expiredRequeue.Count);
            foreach (int index in _expiredRequeue)
                if (index < _entries.Count)
                    QueueHide(index);
            _expiredRequeue.Clear();
        }
        BeginSuppressionBudget();
        int checkBudget = _settings.MaxExternalStatusChecksPerFrame.Value;
        int hideBudget = EffectiveHideBudget;
        int visitBudget = EffectiveQueueVisitBudget;
        // Observe a bounded set for external re-enabling. A still-disabled
        // renderer never calls Hide and never counts as an apply operation.
        int inspect = Math.Min(_retry.Count, Math.Max(0, checkBudget - _statusChecks));
        var retryMetrics = Metrics;
        long retryStart = retryMetrics?.Begin() ?? 0;
        for (int checkedEntry = 0; checkedEntry < inspect && _retry.Count > 0; checkedEntry++)
        {
            if (_retryCursor >= _retry.Count)
                _retryCursor = 0;
            int index = _retry[_retryCursor];
            var e = _entries[index];
            _statusChecks++;
            if (!e.desired || !e.admitted)
            {
                RemoveRetry(index);
                continue;
            }
            if (Time.unscaledTime < e.nextStatusCheck)
            {
                _retryCursor++;
                continue;
            }
            e.nextStatusCheck = Time.unscaledTime + .25f;
            ExternalDisabledChecks++;
            var r = e.renderer;
            if (r != null && r.enabled && !r.forceRenderingOff && (e.gameObject ?? r.gameObject).activeInHierarchy)
            {
                RemoveRetry(index);
                QueueHide(index);
            }
            else
                _retryCursor++;
        }
        if (retryMetrics != null)
        {
            retryMetrics.Elapsed(RuntimeMetrics.Counter.RetryMs, retryStart);
            retryMetrics.Add(RuntimeMetrics.Counter.RetryPasses);
        }
        // Stale, invalid or externally disabled entries cost a visit but not the apply budget, so the queue drains fast to real hides.
        while (_pendingHead >= 0 && _hideAttempts < hideBudget && _queueVisits < visitBudget)
        {
            int index = _pendingHead;
            var e = _entries[index];
            bool valid = e.pendingGeneration == _generation && e.pendingVersion == e.version && e.desired && e.admitted && !e.owned && _boxes[index].valid == 1;
            MetricQueueAge(e, false);
            CancelHide(index, true);
            _queueVisits++;
            if (valid && ValidatePendingGeometry(index))
            {
                ApplyHide(index);
                if (e.owned)
                    _hideAttempts++;
            }
            else
                Metrics?.Add(RuntimeMetrics.Counter.HideInvalidDequeued);
        }
        if (_behindQueuedCount > 0 && !_opticLive)
            ApplyBehindHides();
        StepDisabledLodCatchup();
        ApplyDisabledLods();
    }
    private void Hide(int index)
    {
        var e = _entries[index];
        var r = e.renderer;
        if (e.owned || r == null || !r.enabled || r.forceRenderingOff || !(e.gameObject ?? r.gameObject).activeInHierarchy)
            return;
        e.oldForce = false;
        e.oldShadow = r.shadowCastingMode;
        if (PreserveEntryShadows(e) && e.oldShadow != ShadowCastingMode.Off && e.oldShadow != ShadowCastingMode.ShadowsOnly)
        {
            e.appliedShadow = ShadowCastingMode.ShadowsOnly;
            r.shadowCastingMode = e.appliedShadow;
            NativeWriteTrace.Record(r, NativeWriteTrace.ShadowCastingMode, (int)e.appliedShadow);
        }
        // PC details that nothing else re-enables hide with PC's own mechanism (enabled=false leaves Unity's cull scene);
        // everything else (loot, panes, movables, ShadowsOnly-preserved details) keeps forceRenderingOff/ShadowsOnly.
        else if (e.pc && _pc != null && _pc.CanDisable(r))
        {
            e.appliedShadow = e.oldShadow;
            r.enabled = false;
            NativeWriteTrace.Record(r, NativeWriteTrace.RendererEnabled, 0);
            e.disabledHide = true;
        }
        else
        {
            e.appliedShadow = e.oldShadow;
            r.forceRenderingOff = true;
            NativeWriteTrace.Record(r, NativeWriteTrace.ForceRenderingOff, 1);
        }
        StateWrites++;
        e.owned = true;
        SyncHeldBit(index);
        _deltaCache?.SetOwned(index, true);
        e.ownedIndex = _owned.Count;
        _owned.Add(index);
        Suppressed[e.kind]++;
        HideTransitions++;
        DisabledLodOwned(index, true);
        _auditStudy?.Change(e, 5);
        Metrics?.Add(RuntimeMetrics.Counter.HideApplied);
        MetricQueueAge(e, true);
        ShadowOwnershipChanged(e, true);
        SyncAuditLane(index);
    }
    private string Stale(Slot slot, Camera current)
    {
        SourceTranslation = Vector3.Distance(slot.position, current.transform.position);
        SourceRotation = Quaternion.Angle(slot.rotation, current.transform.rotation);
        SourceProjectionDelta = 0;
        var p = current.projectionMatrix;
        for (int i = 0; i < 16; i++)
            if (i != 8 && i != 9)
                SourceProjectionDelta = Math.Max(SourceProjectionDelta, Math.Abs(p[i] - slot.projection[i]));
        if (slot.generation != _generation)
            return "generation";
        if (current.pixelWidth != _width || current.pixelHeight != _height || current.cullingMask != _mask || current.orthographic)
            return "camera layout";
        if (Time.frameCount - slot.frame > _settings.MaxAge.Value)
            return "age";
        if (SourceTranslation > _settings.MotionDistance.Value)
            return "translation/cut";
        if (SourceRotation > _settings.MotionAngle.Value)
            return "rotation/cut";
        for (int i = 0; i < 16; i++)
            if (i != 8 && i != 9 && Math.Abs(p[i] - slot.projection[i]) > 1e-4)
                return "projection";
        if (Math.Abs(p.m02 - slot.projection.m02) > 8f / _width || Math.Abs(p.m12 - slot.projection.m12) > 8f / _height)
            return "projection jitter";
        return "";
    }
    private Slot _retained;
    private static double MillisecondsSince(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
    private int _nativeJitterPhases;
    private bool RefreshConfirmationPolicy(int phases, int cycle, int required)
    {
        // Only a different set of native jitter positions invalidates proof. EFT doubles the
        // per-position repeat count while an optic is live: same positions, longer cycle, so the
        // stricter requirement applies to new admissions without restoring existing ownership.
        bool positions = _confirmationObserved && phases != _nativeJitterPhases;
        bool changed = positions || _confirmationObserved && (cycle != NativeJitterCycleFrames || required != EffectiveConfirmationQueries);
        if (changed && _host.EngineLive && DiagnosticAvailable)
            ReportDiagnostic("RefreshConfirmationPolicy " + (positions ? "restore" : "retain") + ": phases=" + _nativeJitterPhases + "->" + phases +
                " cycle=" + NativeJitterCycleFrames + "->" + cycle + " required=" + EffectiveConfirmationQueries + "->" + required + " owned=" + _owned.Count);
        _nativeJitterPhases = phases;
        NativeJitterCycleFrames = cycle;
        EffectiveConfirmationQueries = required;
        _confirmationObserved = true;
        if (!positions)
            return true;
        RestoreAllMeasured();
        ApplyMs = RestoreMs;
        DiscardPendingResults();
        Rejection = "jitter confirmation changed";
        return false;
    }
    internal void SyncDepthMapping()
    {
        if (!_disposed)
        {
            double now = Time.realtimeSinceStartupAsDouble;
            _pc.Retained.CheckRetainedCamera(_camera);
            _pc.Retained.UpdateRetainedDetails(now);
            _pc.Lights.CheckLightCamera(_camera);
            _pc.Lights.UpdateLightEligibility(now);
        }
        if (_disposed || _settings.FlipDepthY.Value == _depthMapping)
            return;
        if (_host.EngineLive && DiagnosticAvailable)
            ReportDiagnostic("SyncDepthMapping restore: flipY=" + _depthMapping + "->" + _settings.FlipDepthY.Value + " owned=" + _owned.Count);
        _depthMapping = _settings.FlipDepthY.Value;
        RestoreAll();
        DiscardPendingResults();
        Rejection = "depth Y mapping changed; awaiting fresh result";
    }
    private void OtherCamera(Camera c)
    {
        if (PrepareOpticCamera(c))
            return;
        var metrics = Metrics;
        long inclusiveStart = metrics?.Begin() ?? 0;
        metrics?.Add(RuntimeMetrics.Counter.OtherCameraCalls);
        OtherCallbacks++;
        if (_lastOtherCamera != c)
        {
            _lastOtherCamera = c;
            OtherCameraName = c.name;
        }
        // Record other-camera restoration separately. An unrelated callback
        // must never overwrite the gameplay consumer's measured duration.
        if (c.cameraType != CameraType.Game)
        {
            metrics?.Add(RuntimeMetrics.Counter.OtherNonGame);
            if (metrics != null)
                metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            return;
        }
        if (_owned.Count == 0)
        {
            metrics?.Add(RuntimeMetrics.Counter.OtherNoOwned);
            if (metrics != null)
                metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            return;
        }
        if ((c.cullingMask & _eligibleLayerMask) == 0)
        {
            metrics?.Add(RuntimeMetrics.Counter.OtherMaskExcluded);
            if (metrics != null)
                metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            return;
        }
        long start = Stopwatch.GetTimestamp();
        int count = _owned.Count;
        if (!ReferenceEquals(_diagnosticRestoringCamera, c) && DiagnosticAvailable)
        {
            _diagnosticRestoringCamera = c;
            ReportOtherCameraRestore(c, count);
        }
        try
        {
            RestoreAll();
            OtherRestorations++;
            OtherRestoredRenderers += count;
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            OtherRestoreMs = MillisecondsSince(start);
            OverlayOtherMs += OtherRestoreMs;
            if (metrics != null)
            {
                metrics.Duration(RuntimeMetrics.Counter.OtherRestoreMs, OtherRestoreMs);
                metrics.Add(RuntimeMetrics.Counter.OtherRestoreCalls);
                metrics.Elapsed(RuntimeMetrics.Counter.OtherCameraMs, inclusiveStart);
            }
        }
    }
    private static bool IncrementalPoseReason(string reason) =>
        reason == "translation/cut" || reason == "rotation/cut" || reason == "projection" || reason == "projection jitter" || reason == "age";
    private int _expiryFrame = -1;
    internal long StaleExpiryRestores;
    // Allocated on first expiry; reflection-built engines skip field initializers.
    private List<int> _expiredRequeue;
    private void ExpireHeldVisibility()
    {
        if (_expiryFrame == Time.frameCount)
            return;
        _expiryFrame = Time.frameCount;
        long start = Stopwatch.GetTimestamp();
        int count = Math.Min(_owned.Count, _settings.HideBudget.Value);
        if (count > 0 && _expiredRequeue == null)
            _expiredRequeue = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            int index = _owned[_owned.Count - 1];
            bool behind = _entries[index].behindHide;
            Restore(index);
            _expiredRequeue.Add(index);
            StaleExpiryRestores++;
            if (behind)
            {
                BehindRequeue(index);
                if (!_entries[index].behindQueued)
                    BehindHandBack(index);
            }
        }
        double elapsed = MillisecondsSince(start);
        RestoreMs += elapsed;
        Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs, elapsed);
        Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
    }
    private void ConsumeRetained(string reason)
    {
        ClearConsumerPhases();
        DecodeMs = ApplyMs = 0;
        _holdNewOcclusion = reason != "";
        if (_diagnosticStaleReason != reason)
        {
            _diagnosticStaleReason = reason;
            if (_holdNewOcclusion && !IncrementalPoseReason(reason) && _host.EngineLive && DiagnosticAvailable)
                ReportDiagnostic("Stale restore: reason=" + reason + " SourceTranslation=" + SourceTranslation + " SourceRotation=" + SourceRotation + " SourceProjectionDelta=" + SourceProjectionDelta +
                    " pixels current=" + _camera.pixelWidth + "x" + _camera.pixelHeight + " slot=" + _retained.diagnosticWidth + "x" + _retained.diagnosticHeight +
                    " mask current=0x" + _camera.cullingMask.ToString("X8") + " slot=0x" + _retained.diagnosticMask.ToString("X8") +
                    " generation=" + _generation + "/" + _retained.generation + " owned=" + _owned.Count);
        }
        if (_holdNewOcclusion && !IncrementalPoseReason(reason))
        {
            if (_lastConsumed != _retained.token)
            {
                Rejected++;
                _lastConsumed = _retained.token;
                ObserveFullQueryConsume(false);
            }
            Rejection = reason;
            RestoreAllMeasured();
            ApplyMs = RestoreMs;
            _reconfirmDesired = true;
            return;
        }
        if (reason == "age")
            ExpireHeldVisibility();
        Rejection = reason == "" ? "none" : reason;
        bool opticHold = OpticHoldActive && !_retained.opticMerged;
        _holdNewOcclusion |= opticHold;
        if (opticHold)
        {
            OpticHoldConsumes++;
            Metrics?.Add(RuntimeMetrics.Counter.OpticHoldConsumes);
        }
        if (_lastConsumed == _retained.token && _applied)
        {
            PumpSuppression(EffectiveDebugVisible);
            DecodeMs = ConfirmationMs;
            ApplyMs = RestoreMs + HideApplyMs;
            return;
        }
        if (_lastConsumed != _retained.token)
        {
            if (_holdNewOcclusion)
            {
                Rejected++;
                if (reason != "")
                    IncrementalPoseResults++;
            }
            else
                Accepted++;
            _lastConsumed = _retained.token;
        }
        // An older moving-camera sample may reveal geometry, but cannot
        // admit or apply a new hide. Existing suppression, packed states,
        // queues and proof history survive normal walking and turning.
        double priorRestore = RestoreMs;
        ValidateCoverageResult(_retained);
        TraceFrameBegin(_retained);
        ConsumeData(_retained.data, EffectiveDebugVisible);
        RestoreMs += priorRestore;
        ApplyMs += priorRestore;
        _applied = true;
    }
    private void ConsumeData(uint[] data, bool debugVisible)
    {
        Metrics?.ObserveFrame(Time.frameCount);
        long beforeHides = HideTransitions;
        long beforeRestores = RestoreTransitions;
        long start = Stopwatch.GetTimestamp();
        ClearConsumerPhases();
        if (_classificationInvalid)
            ResetClassification();
        SyncBehindSetting(debugVisible);
        EnsureClassificationCache();
        bool freshSample = _retained == null || _admissionToken != _retained.token;
        _validConfirmationSample = freshSample && !_holdNewOcclusion;
        bool completedObservation = freshSample && ObserveFullQueryConsume(_validConfirmationSample);
        // The optic renders with its own TAA through the same postprocessing statics; keep the
        // FPS camera's confirmation policy while it is live instead of adopting optic values.
        if (!_opticLive)
            EffectiveConfirmationQueries = Math.Max(1, JitterConfirmation.RequiredFor(_settings));
        ConfirmationVisits = 0;
        if (_reconfirmDesired)
        {
            // A rejected pose breaks the temporal proof, not registry
            // membership. Reconfirm only previously occluded candidates;
            // leave packed state/frustum counts and visible lanes intact.
            foreach (int index in _desired)
            {
                var e = _entries[index];
                RemoveWaiting(index);
                e.admitted = false;
                e.occludedSamples = 0;
                AddWaiting(index);
            }
            _reconfirmDesired = false;
        }
        // Tokens identify accepted samples; gaps never count as additional evidence.
        if (freshSample)
            _admissionToken = _retained == null ? -1 : _retained.token;
        PrepareTinyHoleStability(debugVisible);
        DecodeSetupMs = MillisecondsSince(start);
        long phaseStart = Stopwatch.GetTimestamp();
        UpdateVisibilityCache(data);
        CopyFrustumCounts();
        PackedScanMs = MillisecondsSince(phaseStart);
        ChangedRenderers = _deltaCache.RawChangedCount;
        ActionableRenderers = 0;
        ScannedWords = _deltaCache.ScannedWords;
        DecodedWords = _deltaCache.ExaminedWords;
        ExternalRetries = 0;
        int count = 0;
        phaseStart = Stopwatch.GetTimestamp();
        // Detailed reasons are observed only during an explicitly armed trace.
        if (_trace != null)
            for (int i = 0; i < _entries.Count; i++)
                if (_boxes[i].valid == 1 && TryPacketRaw(_retained, i, out int traceRaw))
                    TraceClassification(i, (byte)traceRaw);
        DiagnosticDecodeMs = MillisecondsSince(phaseStart);
        phaseStart = Stopwatch.GetTimestamp();
        PcFollowBeginConsume(debugVisible);
        for (int change = 0; change < _deltaCache.ChangedCount; change++)
        {
            int i = _deltaCache.ChangedIndices[change];
            if (i >= _entries.Count || _boxes[i].valid != 1)
                continue;
            ActionableRenderers++;
            var e = _entries[i];
            byte state = _deltaCache.CurrentStates[change];
            e.lastState = state;
            if (e.pcFollow && !debugVisible)
                PcFollowTransition(i, e, state);
            bool behindFar = false;
            bool revealBehind = false;
            if (_behindActive)
            {
                bool behindHold = state == 3 && _deltaCache.IsBehindHold(i);
                behindFar = behindHold && _deltaCache.IsBehindFar(i);
                if (e.behindHide)
                {
                    if (state == 1)
                        ConvertBehindHide(i, e);
                    else
                        revealBehind = !behindHold;
                }
            }
            if (state == 1)
            {
                AddDesired(i);
                if (e.owned)
                {
                    e.admitted = true;
                    RemoveWaiting(i);
                }
                else if (!e.admitted)
                    AddWaiting(i);
                else
                    QueueHide(i);
            }
            else if (state == 3 && e.owned && !revealBehind)
            {
                // A forced metadata revisit must preserve the same held
                // ownership invariant as a filtered outside transition.
                // A behind hide stays out of desired/admitted/held state: it has no occlusion proof.
                if (!e.behindHide)
                {
                    AddDesired(i);
                    e.admitted = true;
                    RemoveWaiting(i);
                    CancelHide(i);
                    RemoveRetry(i);
                }
            }
            else
            {
                if (e.pending)
                    CancelHide(i);
                if (e.desired)
                    RemoveDesired(i);
                if (e.retry)
                    RemoveRetry(i);
                if (e.waiting)
                    RemoveWaiting(i);
                e.occludedSamples = 0;
                e.admitted = false;
                // Leaving the query frustum is not evidence of visibility.
                // Keep an existing hide until a visible/uncertain result;
                // cancel future hides and admission for offscreen candidates.
                // A behind hide is the exception: it reveals as soon as its lane is no longer behind.
                if (e.owned && (state != 3 || revealBehind))
                    _applyQueue[count++] = -i - 1;
            }
            if (_behindActive)
                BehindObserve(i, e, state, behindFar, data);
            SyncAuditLane(i);
        }
        ClassificationMs = MillisecondsSince(phaseStart);
        var metrics = Metrics;
        if (metrics != null)
        {
            metrics.Duration(RuntimeMetrics.Counter.SetupMs, DecodeSetupMs);
            metrics.Duration(RuntimeMetrics.Counter.ScanMs, PackedScanMs);
            metrics.Duration(RuntimeMetrics.Counter.ClassificationMs, ClassificationMs);
            metrics.Duration(RuntimeMetrics.Counter.DiagnosticDecodeMs, DiagnosticDecodeMs);
            metrics.Add(RuntimeMetrics.Counter.ActionableChanges, ActionableRenderers);
        }
        metrics?.Add(RuntimeMetrics.Counter.SetupCalls);
        metrics?.Add(RuntimeMetrics.Counter.ScanCalls);
        metrics?.Add(RuntimeMetrics.Counter.ClassificationCalls);
        metrics?.Add(RuntimeMetrics.Counter.DiagnosticDecodeCalls);
        if (completedObservation)
            _confirmationClock++;
        DrainTimedConfirmations();
        DecodeMs = MillisecondsSince(start);
        start = Stopwatch.GetTimestamp();
        metrics?.Duration(RuntimeMetrics.Counter.DecodeMs, DecodeMs);
        metrics?.Add(RuntimeMetrics.Counter.DecodeCalls);
        for (int i = 0; i < count; i++)
        {
            int restored = -_applyQueue[i] - 1;
            Restore(restored);
            if (!debugVisible)
                PcFollowAfterRestore(restored);
        }
        RestoreMs = MillisecondsSince(start);
        Metrics?.Duration(RuntimeMetrics.Counter.RestoreMs, RestoreMs);
        Metrics?.Add(RuntimeMetrics.Counter.RestoreCalls);
        ApplyTimedSuppression(debugVisible);
        ApplyMs = MillisecondsSince(start);
        LastNewHides = (int)(HideTransitions - beforeHides);
        LastNewRestores = (int)(RestoreTransitions - beforeRestores);
        ApplyOperations = LastNewHides + LastNewRestores;
    }
    private void PreCull(Camera c)
    {
        if (_disposed || _invalid)
            return;
        long start = Stopwatch.GetTimestamp();
        var metrics = Metrics;
        metrics?.CameraVisit(c, c == _camera ? 0 : 1, _owned.Count);
        long beforeHides = HideTransitions;
        long beforeRestores = RestoreTransitions;
        if (c == _camera)
            RefreshCoverage();
        if (_invalid)
        {
            if (c == _camera && metrics != null)
            {
                metrics.Add(RuntimeMetrics.Counter.ConsumeCoverageInvalid);
                metrics.Elapsed(RuntimeMetrics.Counter.ConsumeMs, start);
                metrics.Add(RuntimeMetrics.Counter.ConsumeCalls);
            }
            return;
        }
        if (Frozen)
        {
            if (c == _camera)
                metrics?.Add(RuntimeMetrics.Counter.ConsumeFrozen);
            if (c == _camera)
                ClearConsumerPhases();
            if (c == _camera)
            {
                LastNewHides = (int)(HideTransitions - beforeHides);
                LastNewRestores = (int)(RestoreTransitions - beforeRestores);
                ApplyOperations = LastNewHides + LastNewRestores;
                ConsumeMs = _dynamicEntries != null && _dynamicEntries.Count > 0 ? MillisecondsSince(start) : 0;
                OverlayConsumeMs += ConsumeMs;
                if (metrics != null)
                {
                    metrics.Elapsed(RuntimeMetrics.Counter.ConsumeMs, start);
                    metrics.Add(RuntimeMetrics.Counter.ConsumeCalls);
                }
            }
            return;
        }
        // Early exit before starting the gameplay timer. The previous code
        // reached its finally block with a stale shared preparation stopwatch.
        if (c != _camera)
        {
            OtherCamera(c);
            return;
        }
        ObserveOpticLive();
        GameplayCallbacks++;
        ClearConsumerPhases();
        DecodeMs = ApplyMs = 0;
        ApplyOperations = ChangedRenderers = DecodedWords = ExternalRetries = ExternalDisabledChecks = ConfirmationVisits = 0;
        try
        {
            // Unrelated cameras see restored geometry; supported optics use
            // the merged query and never trigger this restore/reapply path.
            if (!_host.EngineLive || _host.Mode != TestMode.D)
            {
                if (!_diagnosticInactive && _host.EngineLive && DiagnosticAvailable)
                    ReportDiagnostic("ConsumeInactive restore: EngineLive=" + _host.EngineLive + " SuppressionMode=" + (_host.Mode == TestMode.D) + " owned=" + _owned.Count);
                _diagnosticInactive = true;
                metrics?.Add(RuntimeMetrics.Counter.ConsumeInactive);
                RestoreAllMeasured();
                ApplyMs = RestoreMs;
                return;
            }
            _diagnosticInactive = false;
            SyncDecalPolicy();
            SyncBehindSetting(EffectiveDebugVisible);
            // SSAA changes the shared native cycle for TAA/DLSS/FSR and render scale.
            // A new jitter position set restarts proof; a repeat-count change does not.
            // While the optic (own TAA, shared statics) is live the FPS policy is held.
            if (!_opticLive && !RefreshConfirmationPolicy(JitterConfirmation.NativePhases(), JitterConfirmation.NativeCycleFrames(), JitterConfirmation.RequiredFor(_settings)))
                return;
            Slot newest = null;
            int floor = Math.Max(_lastConsumed, _retained == null ? -1 : _retained.token);
            foreach (var s in _slots)
                if (s != _retained && s.ready)
                {
                    if (s.generation != _generation || s.token <= floor)
                    {
                        metrics?.Add(RuntimeMetrics.Counter.ReadyRejected);
                        s.ready = false;
                        continue;
                    }
                    if (newest == null || s.token > newest.token)
                        newest = s;
                }
            if (newest != null)
            {
                if (_retained != null)
                    _retained.ready = false;
                _retained = newest;
                foreach (var s in _slots)
                    if (s != _retained && s.ready)
                    {
                        metrics?.Add(RuntimeMetrics.Counter.ReadySuperseded);
                        s.ready = false;
                    }
            }
            if (_retained == null)
            {
                metrics?.Add(RuntimeMetrics.Counter.ConsumeAwaitingResult);
                _holdNewOcclusion = true;
                Rejection = "awaiting result; visibility retained";
                return;
            }
            ResultAge = Time.frameCount - _retained.frame;
            string reason = Stale(_retained, c);
            metrics?.Add(RuntimeMetrics.Counter.ConsumedSourceAgeFrames, ResultAge);
            metrics?.Add(RuntimeMetrics.Counter.ConsumedAgeSamples);
            if (metrics != null)
            {
                if (_retained.metricReadSession == metrics.Id)
                {
                    metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeFrames, Time.frameCount - _retained.metricReadFrame);
                    metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeSamples);
                }
                else
                    metrics.Add(RuntimeMetrics.Counter.ConsumedCompletionAgeUnknown);
            }
            ConsumeRetained(reason);
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            ConsumeMs = MillisecondsSince(start);
            OverlayConsumeMs += ConsumeMs;
            metrics?.Duration(RuntimeMetrics.Counter.ConsumeMs, ConsumeMs);
            metrics?.Add(RuntimeMetrics.Counter.ConsumeCalls);
            LastNewHides = (int)(HideTransitions - beforeHides);
            LastNewRestores = (int)(RestoreTransitions - beforeRestores);
            ApplyOperations = LastNewHides + LastNewRestores;
        }
    }
    private void Read(Slot slot, AsyncGPUReadbackRequest request)
    {
        var start = Stopwatch.GetTimestamp();
        var metrics = Metrics;
        bool metricMain = metrics?.CallbackThread() ?? false;
        metrics?.Add(RuntimeMetrics.Counter.Completions);
        try
        {
            if (_disposed || Frozen || slot.generation != _generation)
            {
                metrics?.Add(RuntimeMetrics.Counter.CompletionIgnored);
                return;
            }
            if (request.hasError)
            {
                metrics?.Add(RuntimeMetrics.Counter.CompletionErrors);
                ReadbackErrors++;
                Rejection = "GPU readback";
                _invalid = true;
                ReleaseOpticResources();
                RestoreAll();
                return;
            }
            var data = request.GetData<uint>();
            int count = _words;
            if (data.Length != count || data[0] != _width || data[1] != _height || data[2] != 0 || data[3] != slot.token)
            {
                metrics?.Add(RuntimeMetrics.Counter.CompletionErrors);
                ReadbackErrors++;
                Rejection = "GPU source metadata";
                _invalid = true;
                ReleaseOpticResources();
                RestoreAll();
                return;
            }
            long copyStart = metrics?.Begin() ?? 0;
            data.CopyTo(slot.data);
            if (metrics != null)
            {
                metrics.Elapsed(RuntimeMetrics.Counter.CopyMs, copyStart);
                metrics.Add(RuntimeMetrics.Counter.CopyCalls);
                metrics.Add(RuntimeMetrics.Counter.CopyBytes, data.Length * 4L);
                if (metricMain)
                {
                    slot.metricReadSession = metrics.Id;
                    slot.metricReadFrame = Time.frameCount;
                    metrics.Add(RuntimeMetrics.Counter.CompletionSourceAgeFrames, slot.metricReadFrame - slot.frame);
                    metrics.Add(RuntimeMetrics.Counter.CompletionAgeSamples);
                }
                else
                    metrics.Add(RuntimeMetrics.Counter.CompletionAgeUnknown);
            }
            slot.ready = true;
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            slot.busy = false;
            CallbackMs = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            OverlayCallbackMs += CallbackMs;
            metrics?.Duration(RuntimeMetrics.Counter.CallbackMs, CallbackMs);
            metrics?.Add(RuntimeMetrics.Counter.CallbackCalls);
        }
    }
    private void Audit()
    {
        if (Time.unscaledTime < _nextAudit)
            return;
        _nextAudit = Time.unscaledTime + .25f;
        int begin = _auditCursor;
        int count = Math.Min(64, _entries.Count - begin);
        for (int i = begin; i < begin + count; i++)
        {
            var e = _entries[i];
            if (e.dynamic || e.retired)
                continue;
            uint value = e.renderer == null ? 20u : e.renderer.localToWorldMatrix != e.matrix ? 22u : EligibleNow(e) ? 1u : 0u;
            if (value == 1)
                _eligibleLayerMask |= 1 << e.renderer.gameObject.layer;
            if (value == 22)
            {
                PromoteDynamic(i);
                continue;
            }
            if (_boxes[i].valid != value)
            {
                InvalidateEntry(i);
                if (_boxes[i].valid == 1)
                    Eligible[e.kind]--;
                if (value == 1)
                    Eligible[e.kind]++;
                _boxes[i].valid = value;
                MarkBoundsDirty(i);
            }
        }
        _auditCursor = (begin + count) % _entries.Count;
    }
    private void PreRender(Camera c)
    {
        var metrics = Metrics;
        if (c != null && c == _opticCamera)
        {
            try
            {
                CaptureOpticView();
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
            return;
        }
        if (c != _camera)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareWrongCamera);
            return;
        }
        if (_disposed)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareDisposed);
            return;
        }
        if (_invalid)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareInvalid);
            return;
        }
        if (Frozen)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareFrozen);
            return;
        }
        if (!_host.EngineLive)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareRaidInactive);
            return;
        }
        if (_host.Mode != TestMode.D)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareModeInactive);
            return;
        }
        if (_lastQuery == Time.frameCount)
        {
            metrics?.Add(RuntimeMetrics.Counter.PrepareDuplicateFrame);
            return;
        }
        _watch.Restart();
        Slot slot = null;
        metrics?.CameraVisit(c, 2, _owned.Count);
        try
        {
            if (c.pixelWidth != _width || c.pixelHeight != _height || c.cullingMask != _mask || _detailMode > 0 && DetailDisplaySize() != _detailOutputSize)
            {
                if (DiagnosticAvailable)
                {
                    var display = _detailMode > 0 ? DetailDisplaySize() : _detailOutputSize;
                    ReportDiagnostic("PreRender camera layout restore:" +
                        (c.pixelWidth != _width ? " pixelWidth=" + _width + "->" + c.pixelWidth : "") +
                        (c.pixelHeight != _height ? " pixelHeight=" + _height + "->" + c.pixelHeight : "") +
                        (c.cullingMask != _mask ? " cullingMask=0x" + _mask.ToString("X8") + "->0x" + c.cullingMask.ToString("X8") : "") +
                        (_detailMode > 0 && display != _detailOutputSize ? " DetailDisplaySize=" + _detailOutputSize + "->" + display : "") + " owned=" + _owned.Count);
                }
                _invalid = true;
                Rejection = "camera layout";
                ReleaseOpticResources();
                RestoreAll();
                return;
            }
            SyncDecalPolicy();
            _lastQuery = Time.frameCount;
            Audit();
            FlushBounds();
            _timing?.Drain();
            foreach (var s in _slots)
                if (!s.busy && !s.ready)
                {
                    slot = s;
                    break;
                }
            if (slot == null)
            {
                BusyDrops++;
                _renderCommands?.Clear();
                return;
            }
            PrepareQuerySlot(slot);
            slot.diagnosticWidth = _width;
            slot.diagnosticHeight = _height;
            slot.diagnosticMask = _mask;
            Record(slot);
            slot.busy = true;
            Submitted++;
            metrics?.Add(RuntimeMetrics.Counter.Submissions);
            _lastSubmissionFrame = Time.frameCount;
            Metrics?.Add(RuntimeMetrics.Counter.FullQuerySubmissions);
        }
        catch (Exception ex)
        {
            _renderCommands?.Clear();
            if (slot != null)
            {
                slot.busy = false;
                slot.ready = false;
            }
            Fail(ex);
        }
        finally
        {
            PrepareMs = _watch.Elapsed.TotalMilliseconds;
            OverlayPrepareMs += PrepareMs;
            metrics?.Duration(RuntimeMetrics.Counter.PrepareMs, PrepareMs);
            metrics?.Add(RuntimeMetrics.Counter.PrepareCalls);
        }
    }
    private void Record(Slot slot)
    {
        RecordQueryCommands(slot, new RenderTargetIdentifier(BuiltinRenderTextureType.ResolvedDepth));
    }
    private void RecordQueryCommands(Slot slot, RenderTargetIdentifier sourceDepth)
    {
        var cb = _renderCommands;
        cb.Clear();
        if (_timing != null)
        {
            Marshal.WriteInt32(slot.packet, slot.token);
            cb.IssuePluginEventAndData(_timing.Callback, 0, slot.packet);
        }
        cb.SetComputeIntParam(_shader, ReversedId, SystemInfo.usesReversedZBuffer ? 1 : 0);
        cb.SetComputeIntParam(_shader, SourceTokenId, slot.token);
        // One bind covers the level-0 copy and the query kernel's FullDepth reads.
        BindNearIgnore(cb, slot, false);
        int level0Kernel = _copyKernel;
        int kernel = _queryKernel;
        // The mask is drawn before the level-0 copy and read by it and by the query's full-depth refinements.
        BindActorMask(cb, level0Kernel, kernel);
        Metrics?.Add(RuntimeMetrics.Counter.SnapshotBuilds);
        cb.BeginSample("FuckThisCulling.HiZ");
        for (int i = 0; i < _levels.Count; i++)
        {
            int k = i == 0 ? level0Kernel : _reduceKernel;
            var dst = _levels[i];
            _sourceSize[0] = i == 0 ? _width : _levels[i - 1].width;
            _sourceSize[1] = i == 0 ? _height : _levels[i - 1].height;
            _destSize[0] = dst.width;
            _destSize[1] = dst.height;
            cb.SetComputeIntParams(_shader, SourceSizeId, _sourceSize);
            cb.SetComputeIntParams(_shader, DestinationSizeId, _destSize);
            cb.SetComputeIntParam(_shader, RecordSourceId, i == 0 ? 1 : 0);
            cb.SetComputeBufferParam(_shader, k, DepthInfoId, _info);
            cb.SetComputeTextureParam(_shader, k, SourceId, i == 0 ? sourceDepth : new RenderTargetIdentifier(_levels[i - 1]));
            cb.SetComputeTextureParam(_shader, k, DestinationId, dst);
            cb.DispatchCompute(_shader, k, (dst.width + 7) / 8, (dst.height + 7) / 8, 1);
        }
        cb.EndSample("FuckThisCulling.HiZ");
        if (_timing != null)
            cb.IssuePluginEventAndData(_timing.Callback, 1, slot.packet);
        cb.BeginSample("FuckThisCulling.Query");
        _fullSize[0] = _width;
        _fullSize[1] = _height;
        cb.SetComputeIntParams(_shader, FullSizeId, _fullSize);
        cb.SetComputeIntParam(_shader, BoxCountId, slot.sourceBoxCount);
        cb.SetComputeIntParam(_shader, LevelCountId, _levels.Count);
        cb.SetComputeIntParam(_shader, TopOriginId, slot.flipY ? 1 : 0);
        cb.SetComputeMatrixParam(_shader, VpId, slot.sourceQueryVP);
        cb.SetComputeVectorParam(_shader, CameraPositionId, slot.position);
        cb.SetComputeFloatParam(_shader, NearPlaneId, slot.sourceNear);
        cb.SetComputeFloatParam(_shader, DepthBiasId, slot.sourceBias);
        cb.SetComputeFloatParam(_shader, DepthBiasMaxMetresId, _depthBiasMaxMetres);
        cb.SetComputeVectorParam(_shader, DepthProjectionId, slot.sourceDepthProjection);
        cb.SetComputeMatrixParam(_shader, RasterVpId, slot.sourceRasterVP);
        cb.SetComputeIntParam(_shader, DetailModeId, _detailMode);
        cb.SetComputeVectorParam(_shader, DetailOutputSizeId, new Vector4(_detailOutputSize.x, _detailOutputSize.y, 0, 0));
        cb.SetComputeFloatParam(_shader, DetailMinDistanceId, _detailDistance);
        cb.SetComputeFloatParam(_shader, DetailMaxDiameterId, _detailDiameter);
        cb.SetComputeFloatParam(_shader, DetailMaxVisibleAreaId, _detailVisibleArea);
        cb.SetComputeFloatParam(_shader, DetailBoundsScaleId, _boxScale);
        cb.SetComputeFloatParam(_shader, DetailBoundsPaddingId, _boxPadding);
        cb.SetComputeFloatParam(_shader, DetailStaticBoundsPaddingId, _staticBoxPadding);
        BindDecalPolicy(cb, false);
        BindNearZone(cb, slot, false);
        BindBehind(cb, slot, false);
        cb.SetComputeTextureParam(_shader, kernel, FullDepthId, sourceDepth);
        cb.SetComputeFloatParam(_shader, SmallCullDistanceId, _smallDistanceEnabled ? _smallDistance : 0);
        cb.SetComputeBufferParam(_shader, kernel, BoxesId, _bounds);
        cb.SetComputeBufferParam(_shader, kernel, DepthInfoId, _info);
        cb.SetComputeBufferParam(_shader, kernel, CompactId, slot.buffer);
        BindBoxAxes(cb, kernel);
        for (int i = 0; i < 13; i++)
            cb.SetComputeTextureParam(_shader, kernel, HizIds[i], _levels[Math.Min(i, _levels.Count - 1)]);
        FlushHeldMask(cb);
        cb.SetComputeBufferParam(_shader, kernel, HeldMaskId, _heldMask);
        // TestCompact runs one box per thread (four adjacent threads build one packed word); MergeOptic keeps one thread per packed word.
        int packedWords = (slot.sourceBoxCount + 3) / 4;
        cb.DispatchCompute(_shader, kernel, (packedWords * 4 + 63) / 64, 1, 1);
        int groups = (packedWords + 63) / 64;
        RecordOpticMerge(slot, groups);
        cb.SetComputeIntParam(_shader, PackedWordCountId, _compactWords - 4);
        cb.SetComputeIntParam(_shader, DirtyMaskOffsetId, _compactWords);
        cb.SetComputeBufferParam(_shader, _changeKernel, CompactId, slot.buffer);
        cb.SetComputeBufferParam(_shader, _changeKernel, PreviousVisibilityId, _previousVisibility);
        cb.DispatchCompute(_shader, _changeKernel, _dirtyMaskWords, 1, 1);
        cb.EndSample("FuckThisCulling.Query");
        if (_timing != null)
            cb.IssuePluginEventAndData(_timing.Callback, 2, slot.packet);
        cb.RequestAsyncReadback(slot.buffer, _words * 4, 0, slot.callback);
    }
    private void PostRender(Camera c)
    {
        if (!_disposed && !_invalid && c == _camera && !Frozen)
        {
            Metrics?.CameraVisit(c, 3, _owned.Count);
            _renderCommands?.Clear();
        }
    }
    private void Fail(Exception ex)
    {
        _invalid = true;
        Rejection = "failure";
        ReleaseOpticResources();
        RestoreAll();
        Log.Error("HiZ failed open: " + ex);
        _host.ReportFailure("HiZ failed open: " + ex.Message);
    }
    public void Dispose()
    {
        EndAuditPopulation("engine-disposed");
        if (_disposed)
            return;
        _disposed = true;
        ReleaseAllDisabledLods();
        if (_committed || !_preparing)
            RestoreAll();
        UnbindPcDetailHooks();
        _coverageLifecycle?.Dispose();
        _coverageLifecycle = null;
        if (_committed || !_preparing)
        {
            Camera.onPreCull -= PreCull;
            Camera.onPreRender -= PreRender;
            Camera.onPostRender -= PostRender;
            if (_renderCommands != null && _camera != null)
                _camera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _renderCommands);
        }
        _renderCommands?.Clear();
        if (_opticCommands != null && _opticCamera != null)
            _opticCamera.RemoveCommandBuffer(CameraEvent.BeforeReflections, _opticCommands);
        // Only mode/scene teardown blocks; no steady-state waits or readbacks of images.
        if (_slots.Any(s => s != null && s.busy))
            AsyncGPUReadback.WaitAllRequests();
        ReleaseOpticResources();
        _opticCamera = null;
        _opticManager = null;
        _renderCommands?.Release();
        _renderCommands = null;
        _timing?.Dispose();
        _timing = null;
        foreach (var slot in _slots)
            if (slot != null)
            {
                slot.buffer?.Release();
                slot.buffer = null;
                if (slot.packet != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(slot.packet);
                    slot.packet = IntPtr.Zero;
                }
            }
        _bounds?.Release();
        _bounds = null;
        _info?.Release();
        _info = null;
        _axesBounds?.Release();
        _axesBounds = null;
        _heldMask?.Release();
        _heldMask = null;
        _heldBits = null;
        _heldDirtyMin = int.MaxValue;
        _heldDirtyMax = -1;
        _previousVisibility?.Release();
        _previousVisibility = null;
        ReleaseActorMask();
        foreach (var rt in _levels)
        {
            rt.Release();
            UnityEngine.Object.Destroy(rt);
        }
        _levels.Clear();
    }
}
