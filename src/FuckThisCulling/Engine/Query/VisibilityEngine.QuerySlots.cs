using UnityEngine;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    private sealed partial class Slot
    {
        internal int sourceBoxCount;
        internal Matrix4x4 sourceView;
        internal Matrix4x4 sourceQueryVP;
        internal Matrix4x4 sourceRasterVP;
        internal Vector4 sourceDepthProjection;
        internal float sourceNear;
        internal float sourceBias;
        internal bool opticMerged;
    }

    private void CaptureSource(Slot slot)
    {
        var transform = _camera.transform;
        slot.frame = Time.frameCount;
        slot.position = transform.position;
        slot.rotation = transform.rotation;
        slot.projection = _camera.projectionMatrix;
        slot.flipY = _depthMapping;
        slot.queryProjection = StableQueryProjection(slot.projection, _camera.nonJitteredProjectionMatrix, _width, _height);
        slot.sourceView = _camera.worldToCameraMatrix;
        slot.sourceQueryVP = CensusQueryMatrix(slot, slot.sourceView);
        slot.sourceRasterVP = GL.GetGPUProjectionMatrix(slot.projection, false) * slot.sourceView;
        slot.sourceNear = _camera.nearClipPlane;
        slot.sourceBias = _settings.DepthBias.Value;
        slot.sourceBoxCount = _entries.Count;
        SnapshotCoverage(slot);
    }
    private void PrepareQuerySlot(Slot slot)
    {
        slot.token = ++_serial;
        slot.generation = _generation;
        CaptureSource(slot);
    }
    // The packet carries four one-byte lanes per word after the four-word header; false when the lane lies outside the retained data.
    private static bool TryPacketRaw(Slot slot, int index, out int raw)
    {
        raw = -1;
        if (slot == null || index < 0 || slot.data == null)
            return false;
        int local = 4 + index / 4;
        if (local >= slot.data.Length)
            return false;
        raw = (byte)(slot.data[local] >> ((index & 3) * 8));
        return true;
    }
}
