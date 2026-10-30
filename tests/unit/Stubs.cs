namespace FuckThisCulling
{
    internal sealed class RuntimeMetrics
    {
        internal enum Counter { CanonicalStateTransitions }
        internal void Add(Counter counter,long value=1) { }
    }
    internal static class Plugin
    {
        internal static readonly RuntimeMetrics ActiveRuntimeMeasurement=null;
    }
}
