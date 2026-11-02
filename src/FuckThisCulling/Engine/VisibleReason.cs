namespace FuckThisCulling.Engine;

// State-0 (not proven occluded) reasons emitted by Visibility.compute EvaluateBox (VR_* defines). Pure diagnostics: the state is identical to the
// former reason-0 result. Every value is below 32 so the CPU shortlists that test packet bit 7 (tiny-hole history, reason 33) and the GPU
// MarkChangedWords predicate (state bits, reason 33, behind classes 48..56) never see a difference; change detection stays state + behind class.
// Reason 0 remains the plain visible value of unwritten bytes and of non-FPS producers. Semantic consumers MUST use IsVisible, not reason==0.
// The 6-bit reason field of a packet byte (state in bits 0-1) has two numbering spaces:
//  1. CPU-side VisibleReason values (19, 23..29), the state-0 diagnostics below, classified by IsDiagnostic/IsVisible.
//  2. Raw GPU state reasons, defined only by assets/Visibility.compute (the reason table above EvaluateBox) and used by CPU code as bare numbers
//     (census, behind hides, change mask): 34 optic margin ring, 37 held glimpse, 39 decal visible-share tolerance, 40 near zone,
//     48..56 behind classes. 41 and 42 are retired (FPS lean margin and turn lead): never reuse them. Values are persisted in census output; never renumber.
internal static class VisibleReason
{
    internal const int OrientedInvalid = 19;
    internal const int CoarseOnly = 23;
    internal const int ExactFinest = 24;
    internal const int ExactBudget = 25;
    internal const int HeldVisible = 26;
    internal const int HeldReadCap = 27;
    internal const int DecalShare = 28;
    internal const int TinyHoleVisible = 29;
    internal const int Count = 8;
    // Reasons 19 and 23..29: bit r of this mask.
    private const uint Mask = (1u << OrientedInvalid) | (0x7Fu << CoarseOnly);
    internal static bool IsDiagnostic(int reason) => (uint)reason < 32u && ((Mask >> reason) & 1u) != 0;
    // State 0 with reason 0 or a diagnostic reason: the box ended visible by depth evaluation (excludes near zone 40 and optic ring 34).
    internal static bool IsVisible(int reason) => reason == 0 || IsDiagnostic(reason);
    // Dense slot 0..Count-1 for tallies, -1 for any other reason.
    internal static int Slot(int reason) => reason == OrientedInvalid ? 0 : reason >= CoarseOnly && reason <= TinyHoleVisible ? reason - CoarseOnly + 1 : -1;
    internal static int Reason(int slot) => slot == 0 ? OrientedInvalid : CoarseOnly + slot - 1;
    internal static readonly string[] Names =
    {
        "oriented-invalid-failopen", "coarse-only", "exact-finest", "exact-budget", "held-visible", "held-read-cap", "decal-share", "tiny-hole-visible"
    };
}
