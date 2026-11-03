using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private void FlushHeldMask(CommandBuffer cb)
    {
        var coverage = Boxes.Coverage;
        HeldMask.Flush(cb, _shader, Registry.Capacity, Registry.Count, _host.Mode == TestMode.D ? 1 : 0, coverage.DetailMode >= 2 ? coverage.HeldGlimpseArea : 0);
    }
}
