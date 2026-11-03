using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using static FuckThisCulling.Diagnostics.DiagnosticFormat;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private sealed class TraceSession
    {
        internal struct Change
        {
            internal int frame, token, index, rendererId, incarnation, version, testedVersion;
            internal byte before, after;
        }
        internal struct Frame
        {
            internal int frame, token, source, cycle, confirmation;
            internal bool flipY, debug;
            internal Vector3 position;
            internal Quaternion rotation;
            internal Matrix4x4 projection, query;
        }
        internal byte[] previous;
        internal int[] flips, identities, incarnations;
        internal bool[] mixed;
        internal Change[] changes = new Change[300000];
        internal List<Frame> frames = new List<Frame>(256);
        internal int count, dropped, target, token, frame;
        internal string label;
        internal bool Complete => frames.Count >= target;
    }
    private TraceSession _trace;
    internal bool TraceActive => _trace != null;
    internal bool TraceComplete => _trace != null && _trace.Complete;
    internal string StartTrace(string label, int frames = 64)
    {
        if (_trace != null)
            throw new InvalidOperationException("Export existing trace first");
        _trace = new TraceSession
        {
            previous = Enumerable.Repeat((byte)255, Boxes.Capacity).ToArray(),
            flips = new int[Boxes.Capacity],
            identities = new int[Boxes.Capacity],
            incarnations = new int[Boxes.Capacity],
            mixed = new bool[Boxes.Capacity],
            label = label,
            target = Math.Min(256, Math.Max(8, frames))
        };
        return "Churn trace armed for " + _trace.target + " consumed queries";
    }
    private void TraceFrameBegin(QuerySlot slot)
    {
        var t = _trace;
        if (t == null || t.Complete)
            return;
        t.token = slot.token;
        t.frame = Time.frameCount;
        t.frames.Add(new TraceSession.Frame
        {
            frame = t.frame,
            token = slot.token,
            source = slot.frame,
            position = slot.position,
            rotation = slot.rotation,
            projection = slot.projection,
            query = slot.queryProjection,
            flipY = slot.flipY,
            debug = _host.DebugVisible,
            cycle = NativeJitterCycleFrames,
            confirmation = EffectiveConfirmationQueries
        });
    }
    private void TraceClassification(int index, byte value)
    {
        var t = _trace;
        if (t == null || t.frames.Count == 0 || t.frames.Count > t.target || t.token != _retained?.token)
            return;
        int rendererId = Registry.RendererId(index);
        int incarnation = Registry.Incarnation(index);
        if (t.identities[index] != rendererId || t.incarnations[index] != incarnation)
        {
            if (t.identities[index] != 0)
                t.mixed[index] = true;
            t.identities[index] = rendererId;
            t.incarnations[index] = incarnation;
            t.previous[index] = 255;
        }
        byte previous = t.previous[index];
        t.previous[index] = value;
        if (previous == 255 || (previous & 3) == (value & 3))
            return;
        t.flips[index]++;
        if (t.count < t.changes.Length)
            t.changes[t.count++] = new TraceSession.Change
            {
                frame = t.frame,
                token = t.token,
                index = index,
                before = previous,
                after = value,
                rendererId = rendererId,
                incarnation = incarnation,
                version = Registry.Version(index),
                testedVersion = Registry.IsDynamic(index) && Guards.Versions(_retained.index) != null && (!Guards.IsRecorded(_retained.index) || Guards.VersionsValid(_retained.index)) ? Guards.Versions(_retained.index)[index] : 0
            };
        else
            t.dropped++;
    }
    private static string Csv(string text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";
    internal string ExportTrace()
    {
        var t = _trace;
        if (t == null)
            return "No trace";
        string directory = Path.Combine(ModPaths.EnsureCaptures(), t.label);
        Directory.CreateDirectory(directory);
        using (var writer = new StreamWriter(Path.Combine(directory, "frames.csv")))
        {
            writer.WriteLine("frame,token,sourceFrame,x,y,z,qx,qy,qz,qw,m00,m11,m02,m12,nativeJitterCycle,effectiveConfirmation,depthFlipY,debugVisible,queryM00,queryM11,queryM02,queryM12");
            foreach (var f in t.frames)
                writer.WriteLine(string.Join(",", f.frame, f.token, f.source,
                    R(f.position.x), R(f.position.y), R(f.position.z),
                    R(f.rotation.x), R(f.rotation.y), R(f.rotation.z), R(f.rotation.w),
                    R(f.projection.m00), R(f.projection.m11), R(f.projection.m02), R(f.projection.m12),
                    f.cycle, f.confirmation, f.flipY ? 1 : 0, f.debug ? 1 : 0,
                    R(f.query.m00), R(f.query.m11), R(f.query.m02), R(f.query.m12)));
        }
        using (var writer = new StreamWriter(Path.Combine(directory, "changes.csv")))
        {
            writer.WriteLine("frame,token,index,fromState,toState,fromReason,toReason,rendererId,geometryVersion,testedVersion,incarnation");
            for (int i = 0; i < t.count; i++)
            {
                var c = t.changes[i];
                writer.WriteLine(string.Join(",", c.frame, c.token, c.index, c.before & 3, c.after & 3, c.before >> 2, c.after >> 2, c.rendererId, c.version, c.testedVersion, c.incarnation));
            }
        }
        using (var writer = new StreamWriter(Path.Combine(directory, "renderers.csv")))
        {
            writer.WriteLine("index,flips,kind,pcOwned,name,path,shader,mesh,active,enabled,forceOff,shadowMode,matrixChanged,centerX,centerY,centerZ,extentX,extentY,extentZ,dynamic,version,loot,interactive,window,rendererId,identityChangedDuringTrace,incarnation");
            foreach (int i in Enumerable.Range(0, Registry.Count).Where(i => t.flips[i] > 0).OrderByDescending(i => t.flips[i]))
            {
                var r = Registry.Renderer(i);
                if (Registry.IsRetired(i) || r == null)
                    continue;
                var path = new List<string>();
                for (var p = r.transform; p != null; p = p.parent)
                    path.Add(p.name);
                path.Reverse();
                var box = Boxes.Get(i);
                writer.WriteLine(string.Join(",", i, t.flips[i], Registry.Kind(i), Registry.IsPc(i) ? 1 : 0, Csv(r.name), Csv(string.Join("/", path)),
                    Csv(string.Join(";", r.sharedMaterials.Select(m => m == null || m.shader == null ? "null" : m.shader.name))),
                    Csv(r.GetComponent<MeshFilter>()?.sharedMesh?.name), r.gameObject.activeInHierarchy ? 1 : 0, r.enabled ? 1 : 0, r.forceRenderingOff ? 1 : 0, r.shadowCastingMode,
                    Registry.Matrix(i) != r.localToWorldMatrix ? 1 : 0, R(box.center.x), R(box.center.y), R(box.center.z), R(box.extent.x), R(box.extent.y), R(box.extent.z),
                    Registry.IsDynamic(i) ? 1 : 0, Registry.Version(i), Registry.Loot(i) != null ? 1 : 0, Registry.Interactive(i) != null ? 1 : 0, Registry.Window(i) != null ? 1 : 0, Registry.RendererId(i), t.mixed[i] ? 1 : 0, Registry.Incarnation(i)));
            }
        }
        string summary = $"frames={t.frames.Count} uniqueFlippers={t.flips.Count(x => x > 0)} stateFlips={t.flips.Sum()} recorded={t.count} dropped={t.dropped} identityChangedSlots={t.mixed.Count(x => x)} directory={directory}";
        File.WriteAllText(Path.Combine(directory, "summary.txt"), summary);
        _trace = null;
        return summary;
    }
}
