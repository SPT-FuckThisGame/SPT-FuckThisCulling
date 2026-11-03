namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityDeltaCache
{
    /// <summary>
    /// Whether the lane's reason-33 tiny-hole claim was contradicted by visibility and the cache holds it visible. Diagnostic-only lane lookup; no scan,
    /// reflection or mutation. False for an out-of-range lane.
    /// </summary>
    /// <param name="index">The lane.</param>
    internal bool CensusTinyHoleHeld(int index) => index >= 0 && index < _count && (_wordMetadata[index / 4].Tiny & (2u << ((index & 3) * 8))) != 0;
}
