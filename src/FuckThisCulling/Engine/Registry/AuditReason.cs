namespace FuckThisCulling.Engine;

/// <summary>
/// Why a renderer is, or is not, eligible for Hi-Z coverage. Members are ordered exactly like the existing short-circuit policy
/// (<c>SlotEligibility.EligibilityReason</c> checks them top to bottom and returns the first that applies). Native visibility is a separate axis.
/// </summary>
/// <remarks>
/// <see cref="Player"/> through <see cref="Movable"/> are the coverage reasons returned by <see cref="CoverageClassifier.Coverage"/>.
/// The remaining non-eligible reasons come from the slot and renderer state that <c>SlotEligibility</c> checks around it.
/// </remarks>
internal enum AuditReason
{
    /// <summary>Every check passed; the renderer may be queried and hidden.</summary>
    Eligible,

    /// <summary>The slot is retired: <see cref="RendererRegistry.MarkRetired"/> was called for it.</summary>
    Retired,

    /// <summary>The slot's <c>MeshRenderer</c> no longer exists (Unity null).</summary>
    MissingRenderer,

    /// <summary>The renderer is a Perfect Culling proxy (the gate's proxy set), not an independent colour query.</summary>
    Proxy,

    /// <summary>One of the renderer's materials uses a <c>Time of Day/</c> shader (sky).</summary>
    Sky,

    /// <summary>The renderer is under an <c>EFT.Player</c> subtree (player, bot, held or worn gear).</summary>
    Player,

    /// <summary>An unowned rigidbody, animator or legacy animation drives the renderer, so it stays visible.</summary>
    UnknownDriver,

    /// <summary>The renderer is a glass pane (kind 2) while native procedural glass is active.</summary>
    NativeGlass,

    /// <summary>A <c>WindowBreaker</c> owner is excluded: window culling is off, or the window is damaged or <c>BrakeByDefault</c>.</summary>
    Window,

    /// <summary>A <c>LootItem</c> owner is excluded: loot culling is off, or the loot is in physics, has a rigidbody or platform, or is a corpse.</summary>
    Loot,

    /// <summary>A dynamic renderer with no loot or window owner while movable culling is off.</summary>
    Movable,

    /// <summary>The renderer's GameObject is not active in the hierarchy.</summary>
    Inactive,

    /// <summary>The renderer's layer is not in the camera mask, or is a reserved ambient layer.</summary>
    Layer,

    /// <summary>Everything else passed, but coverage is inactive or panes are excluded by <c>IncludePanes</c>.</summary>
    Policy
}
