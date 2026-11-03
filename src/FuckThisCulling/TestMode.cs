namespace FuckThisCulling;

/// <summary>
/// The two operating modes: <see cref="A"/> is vanilla Perfect Culling, <see cref="D"/> is Hi-Z suppression of the supported static-geometry visibility writers.
/// </summary>
/// <remarks>
/// Numeric values are persisted in runtime metrics and frame CSV captures: A=0 and D=3 must never change, and no B/C values are reintroduced.
/// <c>HiZController</c> is the only writer of the live mode.
/// </remarks>
internal enum TestMode
{
    /// <summary>Vanilla Perfect Culling; no Hi-Z engine owns any renderer. Persisted as 0.</summary>
    A = 0,

    /// <summary>Hi-Z culling active. Persisted as 3.</summary>
    D = 3
}
