namespace FuckThisCulling.Engine;

/// <summary>
/// The captured part of the shadow-preservation policy: the size floor as it was when <see cref="ShadowProxyController"/> last captured it. Immutable; changing
/// the setting later has no effect until the next capture (the start of preparation, or the handoff refresh). The preserved-shadow radius is not captured: it is
/// read live, and a change is applied by the preserved-shadow sweep.
/// </summary>
internal readonly struct ShadowPolicy
{
    /// <summary>
    /// Extra metres an entry that keeps its shadow may drift beyond the radius before it is converted to a full hide. An entry that does not keep its shadow
    /// starts keeping it at the radius itself, so a boundary crossing never flips every frame.
    /// </summary>
    internal const float HysteresisMetres = 5f;

    /// <summary>
    /// The smallest world diameter of a hidden detail whose shadow is preserved. Zero (also before any capture, and outside preparation and the D mode)
    /// preserves every size.
    /// </summary>
    internal readonly float PreservedMinDiameter;

    private ShadowPolicy(float preservedMinDiameter)
    {
        PreservedMinDiameter = preservedMinDiameter;
    }

    /// <summary>
    /// Reads the preserved-shadow threshold. It only applies while the engine prepares or runs in the D mode.
    /// </summary>
    /// <param name="settings">The plugin settings.</param>
    /// <param name="mode">The current test mode.</param>
    /// <param name="preparing">Whether the engine is preparing.</param>
    /// <returns>The snapshot.</returns>
    internal static ShadowPolicy Capture(PluginSettings settings, TestMode mode, bool preparing)
    {
        return new ShadowPolicy(preparing || mode == TestMode.D ? settings.PreservedShadowMinDiameter.Value : 0f);
    }
}
