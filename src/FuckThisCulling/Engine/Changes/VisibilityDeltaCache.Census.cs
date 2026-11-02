namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityDeltaCache
{
    // Diagnostic-only lane lookup; no scan, reflection or mutation.
    internal bool CensusTinyHoleHeld(int index) => index >= 0 && index < _count && (_wordMetadata[index / 4].Tiny & (2u << ((index & 3) * 8))) != 0;
}
