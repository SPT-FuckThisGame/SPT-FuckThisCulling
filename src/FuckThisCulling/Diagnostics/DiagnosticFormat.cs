using System.Globalization;

namespace FuckThisCulling.Diagnostics;

// The round-trip number formatter for captures, metadata and census output (invariant culture), and the always-quoted CSV text field of the census and the churn trace.
// float and double overloads are intentional: a float printed as a double exposes widening noise.
internal static class DiagnosticFormat
{
    internal static string R(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    internal static string R(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A CSV text field that is always quoted; embedded quotes are doubled and null is the empty text. The audit population CSV has its own, conditionally quoting rule.</summary>
    /// <param name="text">The field text.</param>
    internal static string Csv(string text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";
}
