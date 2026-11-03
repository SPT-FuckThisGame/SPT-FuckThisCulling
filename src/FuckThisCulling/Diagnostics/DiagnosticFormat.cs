using System.Globalization;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// The round-trip number formatter for captures, metadata and census output (invariant culture), and the always-quoted CSV text field of the census and the churn trace.
/// The float and double overloads are intentional: a float printed as a double exposes widening noise.
/// </summary>
internal static class DiagnosticFormat
{
    /// <summary>Round-trip (<c>R</c>) text of a double in invariant culture.</summary>
    internal static string R(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>Round-trip (<c>R</c>) text of a float in invariant culture, without widening noise.</summary>
    internal static string R(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A CSV text field that is always quoted; embedded quotes are doubled and null is the empty text. The audit population CSV has its own, conditionally quoting rule.</summary>
    /// <param name="text">The field text.</param>
    internal static string Csv(string text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";
}
