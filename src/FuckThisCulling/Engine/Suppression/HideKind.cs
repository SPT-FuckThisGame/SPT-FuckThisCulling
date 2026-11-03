namespace FuckThisCulling.Engine;

/// <summary>
/// Why the engine holds a renderer hidden. The values are stored as a byte in the <see cref="SuppressionLedger"/>.
/// </summary>
internal enum HideKind : byte
{
    /// <summary>Hidden on occlusion proof (the ordinary path, and a behind hide converted by proof).</summary>
    Proven = 0,

    /// <summary>Hidden without proof because the renderer lies behind the camera (the off-screen behind hide).</summary>
    Behind = 1,
}
