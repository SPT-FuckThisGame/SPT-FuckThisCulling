using System.Globalization;

namespace FuckThisCulling.Diagnostics;

// The one round-trip number formatter for captures, metadata and census output (invariant culture).
// float and double overloads are intentional: a float printed as a double exposes widening noise.
internal static class DiagnosticFormat
{
    internal static string R(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    internal static string R(float value) => value.ToString("R", CultureInfo.InvariantCulture);
}
