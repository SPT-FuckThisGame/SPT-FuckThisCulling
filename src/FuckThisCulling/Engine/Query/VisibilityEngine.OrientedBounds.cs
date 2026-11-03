using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private ComputeBuffer _axesBounds;
    private static readonly int BoxAxesId = Shader.PropertyToID("BoxAxes");
    private static readonly int OrientedBoxesId = Shader.PropertyToID("OrientedBoxes");

    private void BindBoxAxes(CommandBuffer cb, int kernel)
    {
        cb.SetComputeIntParam(_shader, OrientedBoxesId, Boxes.Coverage.OrientedBounds && _axesBounds != null ? 1 : 0);
        if (_axesBounds != null)
            cb.SetComputeBufferParam(_shader, kernel, BoxAxesId, _axesBounds);
    }
}
