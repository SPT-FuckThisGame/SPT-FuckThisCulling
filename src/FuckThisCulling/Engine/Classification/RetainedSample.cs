using System.Collections.Generic;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// What the <see cref="ResultConsumer"/> needs from the retained GPU packet: its token, its source pose and the packet layout. The engine owns the
/// packet slot until the query pipeline is extracted, so it copies these values out at the consume call. A default sample stands for "no retained
/// packet".
/// </summary>
internal readonly struct RetainedSample
{
    /// <summary>Whether a packet is retained; false for the default sample.</summary>
    internal readonly bool Present;

    /// <summary>The query token of the packet; consecutive packets differ by one unless one was never consumed.</summary>
    internal readonly int Token;

    /// <summary>The frame the packet's query was submitted in.</summary>
    internal readonly int Frame;

    /// <summary>The packet generation the query was submitted under.</summary>
    internal readonly int Generation;

    /// <summary>The camera position the query was submitted from.</summary>
    internal readonly Vector3 Position;

    /// <summary>The camera rotation the query was submitted from.</summary>
    internal readonly Quaternion Rotation;

    /// <summary>The camera projection matrix the query was submitted with.</summary>
    internal readonly Matrix4x4 Projection;

    /// <summary>The projection matrix the query box tests used.</summary>
    internal readonly Matrix4x4 QueryProjection;

    // The slots a geometry mutation invalidated while the packet was in flight or retained. The engine's guards own the set and share it with the sample (it is
    // never replaced), so the sample reads it without a copy and never hands it out.
    private readonly HashSet<int> _invalidatedEntries;

    /// <summary>The length of a packet that carries this engine's mask layout, in words.</summary>
    internal readonly int Words;

    /// <summary>The word offset of the packet's change-mask chain header (the compact state words end there).</summary>
    internal readonly int CompactWords;

    /// <summary>Copies the packet values.</summary>
    /// <param name="token">The query token.</param>
    /// <param name="frame">The submission frame.</param>
    /// <param name="generation">The submission generation.</param>
    /// <param name="position">The source camera position.</param>
    /// <param name="rotation">The source camera rotation.</param>
    /// <param name="projection">The source camera projection.</param>
    /// <param name="queryProjection">The query projection.</param>
    /// <param name="invalidatedEntries">The slots invalidated since the packet was recorded.</param>
    /// <param name="words">The expected packet length in words.</param>
    /// <param name="compactWords">The word offset of the change-mask chain header.</param>
    internal RetainedSample(int token, int frame, int generation, Vector3 position, Quaternion rotation, in Matrix4x4 projection, in Matrix4x4 queryProjection,
        HashSet<int> invalidatedEntries, int words, int compactWords)
    {
        Present = true;
        Token = token;
        Frame = frame;
        Generation = generation;
        Position = position;
        Rotation = rotation;
        Projection = projection;
        QueryProjection = queryProjection;
        _invalidatedEntries = invalidatedEntries;
        Words = words;
        CompactWords = compactWords;
    }

    /// <summary>Marks every slot a geometry mutation invalidated while the packet was in flight or retained for a GPU change-mask repair.</summary>
    /// <param name="cache">The delta cache whose lanes are marked.</param>
    internal void MarkGpuRepairs(VisibilityDeltaCache cache)
    {
        foreach (int index in _invalidatedEntries)
            cache.MarkGpuRepair(index);
    }
}

