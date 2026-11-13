using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

/// <summary>
/// One packet of the GPU query ring: the compact result buffer and its CPU copy, the pose and matrices the query was recorded from, the readback state
/// and the diagnostic fields. Plain data; the engine root owns the ring and the retained packet. The per-slot packet-validity state (invalidated
/// entries, version snapshot) is not here: <see cref="PacketGuards"/> keeps it, addressed by <see cref="index"/>. Main thread only.
/// </summary>
internal sealed class QuerySlot
{
    #region Ring and GPU resources

    /// <summary>The slot's position in the ring; the address <see cref="PacketGuards"/> keeps its per-slot state under.</summary>
    internal int index;

    /// <summary>The GPU result buffer the readback copies from.</summary>
    internal ComputeBuffer buffer;

    /// <summary>The CPU copy of the result the readback callback fills; the retained packet's lanes are read and guarded here.</summary>
    internal uint[] data;

    /// <summary>The readback callback bound to this slot.</summary>
    internal Action<AsyncGPUReadbackRequest> callback;

    /// <summary>The native timing event payload (the slot token), allocated with the ring.</summary>
    internal IntPtr packet;

    /// <summary>Whether a readback of this slot is in flight.</summary>
    internal bool busy;

    /// <summary>Whether the readback completed and the packet awaits consumption.</summary>
    internal bool ready;

    #endregion

    #region Stamp

    /// <summary>The frame the query was recorded in.</summary>
    internal int frame;

    /// <summary>The query serial; the GPU echoes it in the packet header and the consumer's token checks compare it.</summary>
    internal int token;

    /// <summary>The packet generation the query was submitted under.</summary>
    internal int generation;

    #endregion

    #region Source view

    /// <summary>The camera position the query was recorded from.</summary>
    internal Vector3 position;

    /// <summary>The camera rotation the query was recorded from.</summary>
    internal Quaternion rotation;

    /// <summary>The camera projection the query was recorded from.</summary>
    internal Matrix4x4 projection;

    /// <summary>The projection with the native jitter removed; the query's stable projection.</summary>
    internal Matrix4x4 queryProjection;

    /// <summary>Whether the depth Y mapping was flipped when the query was recorded.</summary>
    internal bool flipY;

    /// <summary>The number of registry slots the query covered.</summary>
    internal int sourceBoxCount;

    /// <summary>The camera's world-to-camera matrix.</summary>
    internal Matrix4x4 sourceView;

    /// <summary>The GPU clip-space matrix the query tested with.</summary>
    internal Matrix4x4 sourceQueryVP;

    /// <summary>The raster view-projection matrix bound as <c>RasterVP</c>.</summary>
    internal Matrix4x4 sourceRasterVP;

    /// <summary>The depth projection terms derived from the query projection.</summary>
    internal Vector4 sourceDepthProjection;

    /// <summary>The camera's near clip plane.</summary>
    internal float sourceNear;

    /// <summary>The depth bias setting at submission.</summary>
    internal float sourceBias;

    /// <summary>The <see cref="DetailPixelSpace.ThresholdScale"/> factor the detail pixel thresholds were dispatched with: from the detail display height and the query projection.</summary>
    internal float detailThresholdScale;

    /// <summary>Whether the optic merge was recorded into this query.</summary>
    internal bool opticMerged;

    #endregion

    #region Diagnostics

    /// <summary>The camera pixel width at submission, for the stale diagnostic.</summary>
    internal int diagnosticWidth;

    /// <summary>The camera pixel height at submission, for the stale diagnostic.</summary>
    internal int diagnosticHeight;

    /// <summary>The camera culling mask at submission, for the stale diagnostic.</summary>
    internal int diagnosticMask;

    /// <summary>The query clip-space matrix the culling census projects renderers with.</summary>
    internal Matrix4x4 censusQueryVP;

    /// <summary>The registry slot count at submission, which bounds the census's packet lookups.</summary>
    internal int censusBoxCount;

    /// <summary>The runtime measurement session that observed the readback completion, 0 when none did.</summary>
    internal int metricReadSession;

    /// <summary>The frame the readback completed in, valid with <see cref="metricReadSession"/>.</summary>
    internal int metricReadFrame;

    #endregion

    #region Lane access

    /// <summary>
    /// Reads a lane's raw byte from the slot's packet data. The packet carries four one-byte lanes per word after the four-word header.
    /// </summary>
    /// <param name="slot">The packet; may be null.</param>
    /// <param name="index">The registry slot.</param>
    /// <param name="raw">The lane's raw byte (state in the low two bits, reason above), -1 when unavailable.</param>
    /// <returns>False when the packet is null, has no data, or the lane lies outside it.</returns>
    internal static bool TryPacketRaw(QuerySlot slot, int index, out int raw)
    {
        raw = -1;
        if (slot == null || index < 0 || slot.data == null)
            return false;
        int local = 4 + index / 4;
        if (local >= slot.data.Length)
            return false;
        raw = (byte)(slot.data[local] >> ((index & 3) * 8));
        return true;
    }

    #endregion
}
