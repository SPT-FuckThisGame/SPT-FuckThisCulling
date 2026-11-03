namespace FuckThisCulling;

/// <summary>
/// How aggressively distant details are hidden (<c>Distant details/Policy</c>). The numeric value is passed to the GPU query as the detail mode
/// (clamped to 0..2) and recorded as <c>distantDetailPolicy</c> in benchmark captures, so the member order is a persisted contract.
/// Only the Hi-Z (D) mode and its preparation use the configured value; the approximate modes can hide visible distant details but leave collisions and gameplay active.
/// </summary>
public enum DistantDetailPolicy
{
    /// <summary>Requires full occlusion; no tiny-detail shortcuts.</summary>
    Conservative,

    /// <summary>Also hides tiny projected objects.</summary>
    TinyProjectedBounds,

    /// <summary>As <see cref="TinyProjectedBounds"/>, and additionally tolerates tiny visible gaps (tiny-hole refinement and held glimpse).</summary>
    TinyBoundsAndTinyVisibilityHoles
}
