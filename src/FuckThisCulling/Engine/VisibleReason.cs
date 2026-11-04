namespace FuckThisCulling.Engine;

/// <summary>
/// State-0 (not proven occluded) reasons emitted by <c>Visibility.compute</c> <c>EvaluateBox</c> (the <c>VR_*</c> defines). Pure diagnostics: the state is identical to
/// the former reason-0 result.
/// </summary>
/// <remarks>
/// <para>
/// Every value is below 32, so the CPU shortlists that test packet bit 7 (tiny-hole history, reason 33) and the GPU <c>MarkChangedWords</c> predicate (state bits,
/// reason 33, behind classes 48..56) never see a difference; change detection stays state + behind class. Reason 0 remains the plain visible value of unwritten
/// bytes and of non-FPS producers. Semantic consumers MUST use <see cref="IsVisible"/>, not <c>reason == 0</c>.
/// </para>
/// <para>The 6-bit reason field of a packet byte (state in bits 0-1) has two numbering spaces:</para>
/// <list type="number">
/// <item><description>CPU-side <see cref="VisibleReason"/> values (19, 23..29), the state-0 diagnostics below, classified by <see cref="IsDiagnostic"/> and <see cref="IsVisible"/>.</description></item>
/// <item><description>
/// Raw GPU state reasons, defined only by <c>assets/Visibility.compute</c> (the reason table above <c>EvaluateBox</c>) and used by CPU code as bare numbers (census,
/// behind hides, change mask): 34 optic margin ring (state 3 hold only, never state 0), 37 held glimpse, 39 decal visible-share tolerance, 40 near zone, 48..56 behind classes. 41 and 42 are retired
/// (FPS lean margin and turn lead): never reuse them.
/// </description></item>
/// </list>
/// <para>Values are persisted in census output; never renumber.</para>
/// </remarks>
internal static class VisibleReason
{
    /// <summary>19: the oriented projection was rejected; the box fails open before the approximate refinements.</summary>
    internal const int OrientedInvalid = 19;
    /// <summary>23: the coarse Hi-Z test failed at level 0 (no finer level for the exact walk) and no later stage ran or concluded.</summary>
    internal const int CoarseOnly = 23;
    /// <summary>24: the exact walk reached a nonoccluding level-0 cell; visibility is proven at the finest source.</summary>
    internal const int ExactFinest = 24;
    /// <summary>25: the exact walk was abandoned at its cell-read budget (inconclusive; kept visible).</summary>
    internal const int ExactBudget = 25;
    /// <summary>26: the held-glimpse walk ran and the visible area is beyond the held tolerance.</summary>
    internal const int HeldVisible = 26;
    /// <summary>27: the held-glimpse walk was abandoned at its 1024-read cap (inconclusive).</summary>
    internal const int HeldReadCap = 27;
    /// <summary>28: the decal visible-share test ran and the visible cell share exceeded the threshold.</summary>
    internal const int DecalShare = 28;
    /// <summary>29: the detail-hole refinement ran and the visible pixels are beyond the (held) budget.</summary>
    internal const int TinyHoleVisible = 29;
    /// <summary>The number of tally slots (see <see cref="Slot"/>): reason 19 and the 23..29 range.</summary>
    internal const int Count = 8;
    // Reasons 19 and 23..29: bit r of this mask.
    private const uint Mask = (1u << OrientedInvalid) | (0x7Fu << CoarseOnly);
    /// <summary>Whether <paramref name="reason"/> is one of the state-0 diagnostics: 19 or 23..29.</summary>
    /// <param name="reason">The 6-bit reason of a packet byte.</param>
    internal static bool IsDiagnostic(int reason) => (uint)reason < 32u && ((Mask >> reason) & 1u) != 0;
    /// <summary>
    /// Whether state 0 with <paramref name="reason"/> means the box ended visible by depth evaluation: reason 0 or a diagnostic reason. Excludes near zone 40 and
    /// optic ring 34.
    /// </summary>
    /// <param name="reason">The 6-bit reason of a state-0 packet byte.</param>
    internal static bool IsVisible(int reason) => reason == 0 || IsDiagnostic(reason);
    /// <summary>The dense tally slot 0..<see cref="Count"/> - 1 of a diagnostic reason, or -1 for any other reason.</summary>
    /// <param name="reason">The 6-bit reason of a packet byte.</param>
    internal static int Slot(int reason) => reason == OrientedInvalid ? 0 : reason is >= CoarseOnly and <= TinyHoleVisible ? reason - CoarseOnly + 1 : -1;
    /// <summary>The reason of a tally slot; the inverse of <see cref="Slot"/>.</summary>
    /// <param name="slot">A tally slot below <see cref="Count"/>.</param>
    internal static int Reason(int slot) => slot == 0 ? OrientedInvalid : CoarseOnly + slot - 1;
    /// <summary>The census names of the tallied reasons, indexed by tally slot; the census summary prints each with its reason number.</summary>
    internal static readonly string[] Names =
    [
        "oriented-invalid-failopen", "coarse-only", "exact-finest", "exact-budget", "held-visible", "held-read-cap", "decal-share", "tiny-hole-visible"
    ];
}
