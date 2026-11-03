namespace FuckThisCulling.Engine;

/// <summary>
/// The engine-root values a consume reads: debug visibility, the optic state, the freeze, disposal and failure flags, the test mode and the packet
/// generation. The engine owns all of them, so it copies them into a context at the start of a consume and the <see cref="ResultConsumer"/> reads
/// the copy; no component may see the engine itself. None of these values changes while a consume runs.
/// </summary>
internal readonly struct ConsumeContext
{
    /// <summary>Whether the visible-debug overlay forces every renderer visible.</summary>
    internal readonly bool DebugVisible;

    /// <summary>Whether the optic camera rendered this frame.</summary>
    internal readonly bool OpticLive;

    /// <summary>Whether the engine is frozen on a snapshot.</summary>
    internal readonly bool Frozen;

    /// <summary>Whether the engine was disposed.</summary>
    internal readonly bool Disposed;

    /// <summary>Whether the engine failed open.</summary>
    internal readonly bool Invalid;

    /// <summary>The active test mode.</summary>
    internal readonly TestMode Mode;

    /// <summary>The engine's current packet generation.</summary>
    internal readonly int Generation;

    /// <summary>Copies the engine-root values.</summary>
    /// <param name="debugVisible">Whether the visible-debug overlay is on.</param>
    /// <param name="opticLive">Whether the optic camera rendered this frame.</param>
    /// <param name="frozen">Whether the engine is frozen.</param>
    /// <param name="disposed">Whether the engine was disposed.</param>
    /// <param name="invalid">Whether the engine failed open.</param>
    /// <param name="mode">The active test mode.</param>
    /// <param name="generation">The current packet generation.</param>
    internal ConsumeContext(bool debugVisible, bool opticLive, bool frozen, bool disposed, bool invalid, TestMode mode, int generation)
    {
        DebugVisible = debugVisible;
        OpticLive = opticLive;
        Frozen = frozen;
        Disposed = disposed;
        Invalid = invalid;
        Mode = mode;
        Generation = generation;
    }
}
