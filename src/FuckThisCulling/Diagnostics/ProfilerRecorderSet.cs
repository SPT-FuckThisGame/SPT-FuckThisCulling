using System;
using Unity.Profiling;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// The four profiler recorders of one <see cref="RuntimeMetrics"/> capture and whether each reports the unit its column expects.
/// A recorder that failed to open stays default (invalid) and reads unavailable (-1).
/// </summary>
internal sealed class ProfilerRecorderSet : IDisposable
{
    private bool _mainUnit;
    private bool _renderUnit;
    private bool _gcUnit;
    private bool _allocatedUnit;
    private ProfilerRecorder _main;
    private ProfilerRecorder _render;
    private ProfilerRecorder _gc;
    private ProfilerRecorder _allocated;

    /// <summary>Opens the main- and render-thread recorders.</summary>
    internal void OpenThreads()
    {
        _main = ProfilerRecorders.Open(ProfilerCategory.Internal, "Main Thread");
        _render = ProfilerRecorders.Open(ProfilerCategory.Internal, "Render Thread");
    }

    /// <summary>Opens the GC recorders and resolves the unit check of all four columns. Call after <see cref="OpenThreads"/>.</summary>
    internal void OpenMemoryAndUnits()
    {
        _gc = ProfilerRecorders.Open(ProfilerCategory.Memory, "GC.Collect");
        _allocated = ProfilerRecorders.Open(ProfilerCategory.Memory, "GC Allocated In Frame");
        _mainUnit = _main.Valid && _main.UnitType.ToString() == "TimeNanoseconds";
        _renderUnit = _render.Valid && _render.UnitType.ToString() == "TimeNanoseconds";
        _gcUnit = _gc.Valid && _gc.UnitType.ToString() == "TimeNanoseconds";
        _allocatedUnit = _allocated.Valid && _allocated.UnitType.ToString() == "Bytes";
    }

    /// <summary>Latest main-thread sample in nanoseconds, or -1 when unsupported or empty.</summary>
    internal long ReadMain() => Read(_main, _mainUnit);

    /// <summary>Latest render-thread sample in nanoseconds, or -1 when unsupported or empty.</summary>
    internal long ReadRender() => Read(_render, _renderUnit);

    /// <summary>Latest GC.Collect sample in nanoseconds, or -1 when unsupported or empty.</summary>
    internal long ReadGc() => Read(_gc, _gcUnit);

    /// <summary>Latest GC-allocated-in-frame sample in bytes, or -1 when unsupported or empty.</summary>
    internal long ReadAllocated() => Read(_allocated, _allocatedUnit);

    private static long Read(ProfilerRecorder r, bool unit) => unit && r.Valid && r.Count > 0 ? r.LastValue : -1;

    /// <inheritdoc/>
    public void Dispose()
    {
        _main.Dispose();
        _render.Dispose();
        _gc.Dispose();
        _allocated.Dispose();
    }
}
