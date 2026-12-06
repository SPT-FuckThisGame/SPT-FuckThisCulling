using System.Collections.Generic;
using UnityEngine;

namespace FuckThisCulling.Interop;

/// <summary>
/// Recognizes COTI's thermal clone cameras (soft interop, persisted contract: see AGENTS.md), whose renders see the same view as a camera the engine already
/// culls for, so they must not trigger the other-camera full restore.
/// </summary>
/// <remarks>
/// COTI (LennoxP90/SPT-COTI, verified against 3.6.0 commit <c>d8b00c4</c>, <c>Coti.Client/CotiThermalCamera.cs</c> and <c>CotiOpticThermalCamera.cs</c>) renders two
/// perspective Game cameras into render textures, at its sensor rate (60 Hz by default), one depth step before the camera they copy:
/// <list type="bullet">
/// <item><see cref="EyeCameraName"/> is parented to <c>Camera.main</c> with an identity local pose, copies its culling mask and field of view, and uses the eye's
/// projection cropped to the filled tubes. Its frustum is a subset of the gameplay camera's, so the gameplay hidden set is valid for it.</item>
/// <item><see cref="OpticCameraName"/> copies the optic camera's pose and field of view, so it sees what the optic camera sees. It is accepted only while the optic view
/// is supported and live, the same condition under which the optic camera itself renders without a restore.</item>
/// </list>
/// A camera's name is read once per instance and cached by instance id (instance ids are never reused within a session); the structural guards run every call.
/// Any rename in COTI makes its cameras ordinary other cameras again (full restore), never an error. Main thread only.
/// </remarks>
internal sealed class CotiThermalViews
{
    /// <summary>The name COTI gives its eye-following thermal clone.</summary>
    internal const string EyeCameraName = "CotiThermalCamera";

    /// <summary>The name COTI gives its magnified (optic) thermal clone.</summary>
    internal const string OpticCameraName = "CotiOpticThermalCamera";

    private enum Kind : byte
    {
        None,
        Eye,
        Optic,
    }

    private readonly Dictionary<int, Kind> _kinds = new();

    /// <summary>Whether <paramref name="c"/> is a COTI thermal clone whose view the engine's current hidden set already serves.</summary>
    /// <param name="c">A non-gameplay Game camera about to render.</param>
    /// <param name="gameplay">The prepared gameplay camera; null when none.</param>
    /// <param name="opticServed">Whether the optic view is supported and live, so the optic camera renders without a restore.</param>
    internal bool SharesView(Camera c, Camera gameplay, bool opticServed)
    {
        return KindOf(c) switch
        {
            Kind.Eye => gameplay != null && c.transform.parent == gameplay.transform,
            Kind.Optic => opticServed,
            _ => false,
        };
    }

    private Kind KindOf(Camera c)
    {
        int id = c.GetInstanceID();
        if (_kinds.TryGetValue(id, out var kind))
            return kind;
        // Camera.name allocates; read it once per camera instance.
        string name = c.name;
        kind = name == EyeCameraName ? Kind.Eye : name == OpticCameraName ? Kind.Optic : Kind.None;
        _kinds.Add(id, kind);
        return kind;
    }
}
