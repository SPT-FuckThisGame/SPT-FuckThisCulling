using System.Text.RegularExpressions;

namespace FuckThisCulling.NativeProfile;

internal sealed record Bucket(string Name, Regex Pattern);
