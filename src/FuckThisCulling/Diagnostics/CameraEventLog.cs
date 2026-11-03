using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// Camera identities and the ordered camera-callback events of one <see cref="RuntimeMetrics"/> capture. Main-thread only;
/// identity and event overflow are counted in the owning <see cref="CounterLedger"/>, never silently lost.
/// </summary>
internal sealed class CameraEventLog
{
    private const int EventCapacity = 32768;
    private const int CameraCapacity = 64;
    private readonly Camera[] _cameras = new Camera[CameraCapacity];
    private readonly CameraEvent[] _events = new CameraEvent[EventCapacity];
    private int _eventCount;
    private int _cameraCount;

    private struct CameraEvent
    {
        internal int frame;
        internal int identity;
        internal int stage;
        internal int owned;
        internal int order;
        internal int thread;
    }

    /// <summary>Records one camera callback at <paramref name="frame"/>; assigns the camera an identity on first sight.</summary>
    internal void Visit(CounterLedger counters, Camera camera, int frame, int stage, int owned)
    {
        int identity = -1;
        for (int i = 0; i < _cameraCount; i++)
            if (ReferenceEquals(_cameras[i], camera))
            {
                identity = i;
                break;
            }
        if (identity < 0)
        {
            if (_cameraCount < CameraCapacity)
            {
                identity = _cameraCount;
                _cameras[_cameraCount++] = camera;
            }
            else
                counters.Add(RuntimeMetrics.Counter.CameraIdentityDrops, 1);
        }
        if (_eventCount == EventCapacity)
        {
            counters.Add(RuntimeMetrics.Counter.CameraEventDrops, 1);
            return;
        }
        _events[_eventCount] = new CameraEvent
        {
            frame = frame,
            identity = identity,
            stage = stage,
            owned = owned,
            order = _eventCount,
            thread = Thread.CurrentThread.ManagedThreadId
        };
        _eventCount++;
    }

    /// <summary>Writes the cameras sidecar CSV.</summary>
    internal void WriteCsv(string path)
    {
        using (var writer = new StreamWriter(path))
        {
            writer.WriteLine("order,frame,cameraIdentity,stage,ownedBefore,threadId");
            for (int i = 0; i < _eventCount; i++)
            {
                var e = _events[i];
                writer.WriteLine(string.Join(",", e.order, e.frame, e.identity, e.stage, e.owned, e.thread));
            }
        }
    }

    /// <summary>Appends one provenance line per camera identity.</summary>
    internal void AppendIdentities(StringBuilder text)
    {
        for (int i = 0; i < _cameraCount; i++)
        {
            var c = _cameras[i];
            text.AppendLine("cameraIdentity." + i + "=" +
                (c == null ? "destroyed/unavailable" : c.GetInstanceID() + ";" + c.name + ";type=" + c.cameraType + ";mask=" + c.cullingMask));
        }
    }
}
