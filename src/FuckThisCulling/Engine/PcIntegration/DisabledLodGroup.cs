using System;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The tracked state of one LODGroup considered for hidden-LOD disabling. A passive record: the controller and the shadow policy link it by reference
/// (<see cref="shadowMembers"/> back to <see cref="ShadowLodState.lodGroup"/>), so the fields are <c>internal</c>. Only <see cref="DisabledLodController"/>, <see cref="LodGroupResolver"/> and <see cref="LodGroupSwitch"/> write them.
/// </summary>
internal sealed class DisabledLodGroup
{
    /// <summary>The native group; null after its scene was destroyed.</summary>
    internal LODGroup group;

    /// <summary>The group's game object, cached at discovery to skip the native <c>.gameObject</c> getter on every audit/apply visit.</summary>
    internal GameObject go;

    /// <summary>Realtime (<c>Time.realtimeSinceStartup</c>) of the last successful <c>GetLODs</c> membership validation (apply or cursor).</summary>
    internal float membershipValidatedAt = float.NegativeInfinity;

    /// <summary>The registry slots of the group's colour members.</summary>
    internal int[] members = [];

    /// <summary>The group's managed shadow-proxy members.</summary>
    internal ShadowLodState[] shadowMembers = [];

    /// <summary>Counted hidden colour members, counted hidden shadow members, and the position in the active list (-1 when enabled).</summary>
    internal int hidden, shadowHidden, activeIndex = -1;

    /// <summary>
    /// Dwell start of the complete group: <c>Time.realtimeSinceStartup</c> when it last became completely hidden, -1 once a member is revealed (the queue slot is then dropped).
    /// <c>queuedAt</c> is the time its current queue slot represents (<c>hiddenSince</c> differs after a cancel and re-hide).
    /// </summary>
    internal float hiddenSince = -1f, queuedAt;

    /// <summary>Whether the controller disabled the group, whether the group can never be disabled, and whether it holds a dwell-queue slot.</summary>
    internal bool disabled, ineligible, queued;

    /// <summary>The first cause of ineligibility (census diagnostics only).</summary>
    internal string ineligibleReason;
}
