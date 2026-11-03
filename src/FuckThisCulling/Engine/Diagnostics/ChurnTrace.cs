using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using static FuckThisCulling.Diagnostics.DiagnosticFormat;

namespace FuckThisCulling.Engine;

/// <summary>
/// One armed renderer churn trace: the per-frame query poses, every changed visibility state per registry slot and the slots that flip most, exported to
/// <c>frames.csv</c>, <c>changes.csv</c>, <c>renderers.csv</c> and <c>summary.txt</c> under the captures directory.
/// </summary>
/// <remarks>
/// The engine root creates one when a trace is armed, feeds it from the consume path while it is not <see cref="Complete"/>, and drops it after
/// <see cref="Export"/>. It reads the registry, the boxes and the packet guards handed in per call and writes nothing but its own arrays and the export
/// files. The change buffer is allocated once per trace; nothing allocates per frame. Main thread only.
/// </remarks>
internal sealed class ChurnTrace
{
    #region Records

    /// <summary>One slot whose visibility state changed between two consumed queries.</summary>
    internal struct Change
    {
        /// <summary>The frame, query token, registry slot, renderer id, registration incarnation, current registry version and packet-tested version (0 when none was recorded) the change was observed under.</summary>
        internal int frame, token, index, rendererId, incarnation, version, testedVersion;
        /// <summary>The raw lane byte of the previous and of the new consume (state in the low two bits, reason above).</summary>
        internal byte before, after;
    }

    /// <summary>The query pose and the settings one traced frame was consumed under.</summary>
    internal struct Frame
    {
        /// <summary>The <c>Time.frameCount</c> of the consume, the query token, the frame the query pose was taken in, the native jitter cycle length and the effective confirmation query count.</summary>
        internal int frame, token, source, cycle, confirmation;
        /// <summary>Whether the query projection is flipped in Y, and the host's debug-visible flag.</summary>
        internal bool flipY, debug;
        /// <summary>The query camera position.</summary>
        internal Vector3 position;
        /// <summary>The query camera rotation.</summary>
        internal Quaternion rotation;
        /// <summary>The camera projection and the query projection of the consumed slot.</summary>
        internal Matrix4x4 projection, query;
    }

    #endregion

    #region State

    // Last classification byte per slot (255 = none yet), the state flips per slot and the identity each slot's counts belong to.
    private readonly byte[] _previous;
    private readonly int[] _flips, _identities, _incarnations;
    private readonly bool[] _mixed;
    private readonly Change[] _changes = new Change[300000];
    private readonly List<Frame> _frames = new(256);
    private readonly int _target;
    private readonly string _label;
    private int _count, _dropped, _token, _frame;

    #endregion

    #region Arming

    /// <summary>Arms a trace sized to the registry's slot capacity.</summary>
    /// <param name="label">The captures sub-directory name the export writes to.</param>
    /// <param name="frameCount">The requested number of consumed queries; clamped to 8..256.</param>
    /// <param name="capacity">The query boxes' slot capacity.</param>
    internal ChurnTrace(string label, int frameCount, int capacity)
    {
        _previous = Enumerable.Repeat((byte)255, capacity).ToArray();
        _flips = new int[capacity];
        _identities = new int[capacity];
        _incarnations = new int[capacity];
        _mixed = new bool[capacity];
        _label = label;
        _target = Math.Min(256, Math.Max(8, frameCount));
    }

    /// <summary>Whether the traced frames reached the requested count.</summary>
    internal bool Complete => _frames.Count >= _target;

    /// <summary>The number of consumed queries the trace was armed for, after clamping.</summary>
    internal int Target => _target;

    #endregion

    #region Recording

    /// <summary>Starts a traced frame from the retained query slot; ignored once the trace is <see cref="Complete"/>.</summary>
    /// <param name="slot">The consumed query slot.</param>
    /// <param name="debugVisible">The host's debug-visible flag.</param>
    /// <param name="cycleFrames">The native jitter cycle length.</param>
    /// <param name="confirmation">The effective confirmation query count.</param>
    internal void FrameBegin(QuerySlot slot, bool debugVisible, int cycleFrames, int confirmation)
    {
        if (Complete)
            return;
        _token = slot.token;
        _frame = Time.frameCount;
        _frames.Add(new Frame
        {
            frame = _frame,
            token = slot.token,
            source = slot.frame,
            position = slot.position,
            rotation = slot.rotation,
            projection = slot.projection,
            query = slot.queryProjection,
            flipY = slot.flipY,
            debug = debugVisible,
            cycle = cycleFrames,
            confirmation = confirmation
        });
    }

    /// <summary>Records one slot's classification byte of the retained packet and, when its state differs from the previous consume, one change.</summary>
    /// <param name="index">The registry slot.</param>
    /// <param name="value">The packet's raw lane byte (state in the low two bits, reason above).</param>
    /// <param name="retained">The retained query slot the lane came from.</param>
    /// <param name="registry">The slot registry the identity and version are read from.</param>
    /// <param name="guards">The packet guards whose version snapshot gives the tested version.</param>
    internal void Classify(int index, byte value, QuerySlot retained, RendererRegistry registry, PacketGuards guards)
    {
        if (_frames.Count == 0 || _frames.Count > _target || _token != retained?.token)
            return;
        int rendererId = registry.RendererId(index);
        int incarnation = registry.Incarnation(index);
        if (_identities[index] != rendererId || _incarnations[index] != incarnation)
        {
            if (_identities[index] != 0)
                _mixed[index] = true;
            _identities[index] = rendererId;
            _incarnations[index] = incarnation;
            _previous[index] = 255;
        }
        byte before = _previous[index];
        _previous[index] = value;
        if (before == 255 || (before & 3) == (value & 3))
            return;
        _flips[index]++;
        if (_count < _changes.Length)
        {
            int testedVersion = 0;
            if (registry.IsDynamic(index) && (!guards.IsRecorded(retained.index) || guards.VersionsValid(retained.index)))
                guards.TryGetVersion(retained.index, index, out testedVersion);
            _changes[_count++] = new Change
            {
                frame = _frame,
                token = _token,
                index = index,
                before = before,
                after = value,
                rendererId = rendererId,
                incarnation = incarnation,
                version = registry.Version(index),
                testedVersion = testedVersion
            };
        }
        else
        {
            _dropped++;
        }
    }

    #endregion

    #region Export

    /// <summary>Writes the four trace files under a new captures directory and returns the summary line.</summary>
    /// <param name="registry">The slot registry the flipping renderers are described from.</param>
    /// <param name="boxes">The query boxes whose current box each flipping renderer reports.</param>
    internal string Export(RendererRegistry registry, QueryBoxes boxes)
    {
        string directory = Path.Combine(ModPaths.EnsureCaptures(), _label);
        Directory.CreateDirectory(directory);
        using (var writer = new StreamWriter(Path.Combine(directory, "frames.csv")))
        {
            writer.WriteLine("frame,token,sourceFrame,x,y,z,qx,qy,qz,qw,m00,m11,m02,m12,nativeJitterCycle,effectiveConfirmation,depthFlipY,debugVisible,queryM00,queryM11,queryM02,queryM12");
            foreach (var f in _frames)
            {
                writer.WriteLine(string.Join(",", f.frame, f.token, f.source,
                    R(f.position.x), R(f.position.y), R(f.position.z),
                    R(f.rotation.x), R(f.rotation.y), R(f.rotation.z), R(f.rotation.w),
                    R(f.projection.m00), R(f.projection.m11), R(f.projection.m02), R(f.projection.m12),
                    f.cycle, f.confirmation, f.flipY ? 1 : 0, f.debug ? 1 : 0,
                    R(f.query.m00), R(f.query.m11), R(f.query.m02), R(f.query.m12)));
            }
        }
        using (var writer = new StreamWriter(Path.Combine(directory, "changes.csv")))
        {
            writer.WriteLine("frame,token,index,fromState,toState,fromReason,toReason,rendererId,geometryVersion,testedVersion,incarnation");
            for (int i = 0; i < _count; i++)
            {
                var c = _changes[i];
                writer.WriteLine(string.Join(",", c.frame, c.token, c.index, c.before & 3, c.after & 3, c.before >> 2, c.after >> 2, c.rendererId, c.version, c.testedVersion, c.incarnation));
            }
        }
        using (var writer = new StreamWriter(Path.Combine(directory, "renderers.csv")))
        {
            writer.WriteLine("index,flips,kind,pcOwned,name,path,shader,mesh,active,enabled,forceOff,shadowMode,matrixChanged,centerX,centerY,centerZ,extentX,extentY,extentZ,dynamic,version,loot,interactive,window,rendererId,identityChangedDuringTrace,incarnation");
            foreach (int i in Enumerable.Range(0, registry.Count).Where(i => _flips[i] > 0).OrderByDescending(i => _flips[i]))
            {
                var r = registry.Renderer(i);
                if (registry.IsRetired(i) || r == null)
                    continue;
                var path = new List<string>();
                for (var p = r.transform; p != null; p = p.parent)
                    path.Add(p.name);
                path.Reverse();
                var box = boxes.Get(i);
                writer.WriteLine(string.Join(",", i, _flips[i], registry.Kind(i), registry.IsPc(i) ? 1 : 0, Csv(r.name), Csv(string.Join("/", path)),
                    Csv(string.Join(";", r.sharedMaterials.Select(m => m == null || m.shader == null ? "null" : m.shader.name))),
                    Csv(r.GetComponent<MeshFilter>()?.sharedMesh?.name), r.gameObject.activeInHierarchy ? 1 : 0, r.enabled ? 1 : 0, r.forceRenderingOff ? 1 : 0, r.shadowCastingMode,
                    registry.Matrix(i) != r.localToWorldMatrix ? 1 : 0, R(box.center.x), R(box.center.y), R(box.center.z), R(box.extent.x), R(box.extent.y), R(box.extent.z),
                    registry.IsDynamic(i) ? 1 : 0, registry.Version(i), registry.Loot(i) != null ? 1 : 0, registry.Interactive(i) != null ? 1 : 0, registry.Window(i) != null ? 1 : 0, registry.RendererId(i), _mixed[i] ? 1 : 0, registry.Incarnation(i)));
            }
        }
        string summary = $"frames={_frames.Count} uniqueFlippers={_flips.Count(x => x > 0)} stateFlips={_flips.Sum()} recorded={_count} dropped={_dropped} identityChangedSlots={_mixed.Count(x => x)} directory={directory}";
        File.WriteAllText(Path.Combine(directory, "summary.txt"), summary);
        return summary;
    }

    #endregion
}
