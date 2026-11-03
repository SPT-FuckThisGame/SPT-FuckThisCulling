namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    /// <summary>The number of renderers the startup seed has claimed since the engine was created.</summary>
    internal int StartupSuppressed => Ledger.StartupSuppressed;
}
