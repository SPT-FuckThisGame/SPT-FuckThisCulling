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

    // Cached at discovery: skips the native .gameObject getter on every audit/apply visit.
    /// <summary>The group's game object.</summary>
    internal GameObject go;

    // Time.realtimeSinceStartup of the last successful GetLODs membership validation (apply or cursor).
    /// <summary>Realtime of the last successful membership validation.</summary>
    internal float membershipValidatedAt = float.NegativeInfinity;

    /// <summary>The registry slots of the group's colour members.</summary>
    internal int[] members = Array.Empty<int>();

    /// <summary>The group's managed shadow-proxy members.</summary>
    internal ShadowLodState[] shadowMembers = Array.Empty<ShadowLodState>();

    /// <summary>Counted hidden colour members, counted hidden shadow members, and the position in the active list (-1 when enabled).</summary>
    internal int hidden, shadowHidden, activeIndex = -1;

    // Time.realtimeSinceStartup when the group last became completely hidden; -1 once a member is revealed (queue slot is then dropped).
    // queuedAt is the time its current queue slot represents (hiddenSince differs after a cancel + re-hide).
    /// <summary>Dwell start of the complete group (-1 when not complete) and the time its queue slot represents.</summary>
    internal float hiddenSince = -1f, queuedAt;

    /// <summary>Whether the controller disabled the group, whether the group can never be disabled, and whether it holds a dwell-queue slot.</summary>
    internal bool disabled, ineligible, queued;

    // First cause of ineligibility (census diagnostics only).
    /// <summary>The first cause of ineligibility, for census diagnostics.</summary>
    internal string ineligibleReason;
}
