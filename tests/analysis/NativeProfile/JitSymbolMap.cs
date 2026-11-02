using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FuckThisCulling.NativeProfile;

// Offline, process-specific symbols. Exact misses deliberately mask range matches.
internal sealed class JitSymbolMap
{
    private const string Header = "address\tstatus\tcodeStart\tcodeSize\tnameBase64";
    private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly string[] UtcFormats = { "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'" };
    private readonly JitSymbol[] _ranges;
    internal string RequestId { get; }
    internal JitProcessIdentity Identity { get; }
    internal JitTraceIdentity TraceIdentity { get; }
    internal IReadOnlyDictionary<ulong, JitSymbol> Records { get; }

    private JitSymbolMap(string requestId, JitProcessIdentity identity, JitTraceIdentity traceIdentity, Dictionary<ulong, JitSymbol> records, JitSymbol[] ranges)
    {
        RequestId = requestId;
        Identity = identity;
        TraceIdentity = traceIdentity;
        Records = new ReadOnlyDictionary<ulong, JitSymbol>(records);
        _ranges = ranges;
    }

    internal void ValidateIdentity(JitTraceIdentity captured)
    {
        if (captured == null)
            throw new InvalidDataException("Captured JIT trace identity is absent.");
        if (captured.ProcessId != Identity.ProcessId)
            throw new InvalidDataException("JIT sidecar process ID does not match the captured process.");
        if (!string.Equals(captured.ImageName, TraceIdentity.ImageName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("JIT sidecar image name does not match the captured process.");
        if (captured.FirstSampleUtc != TraceIdentity.FirstSampleUtc || captured.LastSampleUtc != TraceIdentity.LastSampleUtc)
            throw new InvalidDataException("JIT sidecar sample interval does not match the captured trace.");
        if (!Identity.ProcessStartUtc.HasValue || Identity.ProcessStartUtc.Value >= captured.FirstSampleUtc)
            throw new InvalidDataException("JIT resolver process must have started before the trace's first sample.");
    }

    internal JitSymbol Lookup(ulong address)
    {
        if (Records.TryGetValue(address, out var exact))
            return exact;
        int low = 0;
        int high = _ranges.Length - 1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            var symbol = _ranges[middle];
            if (address < symbol.CodeStart)
                high = middle - 1;
            else if (address - symbol.CodeStart >= symbol.CodeSize)
                low = middle + 1;
            else
                return symbol;
        }
        return null;
    }

    internal static JitSymbolMap Parse(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        using var input = lines.GetEnumerator();
        int lineNumber = 0;
        string Next()
        {
            if (!input.MoveNext())
                throw new InvalidDataException("Incomplete JIT symbol sidecar.");
            lineNumber++;
            return input.Current ?? throw new InvalidDataException("Null JIT sidecar line " + lineNumber + ".");
        }
        if (Next() != "#ftc-jit-symbols-v1")
            throw new InvalidDataException("Expected JIT symbol sidecar v1.");
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        string line;
        while ((line = Next()) != Header)
        {
            int separator = line.IndexOf('=');
            if (!line.StartsWith("#", StringComparison.Ordinal) || separator <= 1)
                throw new InvalidDataException("Invalid JIT sidecar metadata or header on line " + lineNumber + ".");
            string key = line.Substring(1, separator - 1);
            string value = line.Substring(separator + 1);
            if (key != "requestId" && key != "processId" && key != "processStartUtc" && key != "capturedUtc" && key != "domain" &&
                key != "imageName" && key != "firstSampleUtc" && key != "lastSampleUtc")
                throw new InvalidDataException("Unknown JIT sidecar metadata: " + key + ".");
            if (!metadata.TryAdd(key, value))
                throw new InvalidDataException("Duplicate JIT sidecar metadata: " + key + ".");
        }
        if (metadata.Count != 8)
            throw new InvalidDataException("Missing required JIT sidecar metadata.");
        string requestId = metadata["requestId"];
        if (requestId.Length != 32 || !Guid.TryParseExact(requestId, "N", out _))
            throw new InvalidDataException("JIT sidecar requestId must be a GUID in N form.");
        if (!int.TryParse(metadata["processId"], NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
            throw new InvalidDataException("JIT sidecar processId must be positive.");
        var identity = new JitProcessIdentity(pid, ParseUtc(metadata["processStartUtc"], "processStartUtc"));
        string imageName = metadata["imageName"];
        if (string.IsNullOrWhiteSpace(imageName) || imageName == "." || imageName == ".." ||
            imageName.Any(c => c == '/' || c == '\\' || c == ':' || char.IsControl(c)))
            throw new InvalidDataException("JIT sidecar imageName must be a nonempty filename.");
        var traceIdentity = new JitTraceIdentity(pid, imageName, ParseUtc(metadata["firstSampleUtc"], "firstSampleUtc"),
            ParseUtc(metadata["lastSampleUtc"], "lastSampleUtc"));
        if (traceIdentity.FirstSampleUtc > traceIdentity.LastSampleUtc)
            throw new InvalidDataException("JIT sidecar sample interval is reversed.");
        if (identity.ProcessStartUtc.Value >= traceIdentity.FirstSampleUtc)
            throw new InvalidDataException("JIT resolver process must have started before the trace's first sample.");
        ParseUtc(metadata["capturedUtc"], "capturedUtc");
        ParseAddress(metadata["domain"], "domain");
        var records = new Dictionary<ulong, JitSymbol>();
        while (input.MoveNext())
        {
            lineNumber++;
            line = input.Current;
            if (line == null)
                throw new InvalidDataException("Null JIT sidecar line " + lineNumber + ".");
            var fields = line.Split('\t');
            if (fields.Length != 5)
                throw new InvalidDataException("Expected five JIT symbol columns on line " + lineNumber + ".");
            ulong address = ParseAddress(fields[0], "address");
            JitSymbol symbol = null;
            if (fields[1] == "miss")
            {
                if (fields[2].Length != 0 || fields[3].Length != 0 || fields[4].Length != 0)
                    throw new InvalidDataException("JIT miss must have empty code and name fields on line " + lineNumber + ".");
            }
            else if (fields[1] == "ok")
            {
                ulong start = ParseAddress(fields[2], "codeStart");
                if (!ulong.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out ulong size) || size == 0)
                    throw new InvalidDataException("JIT codeSize must be a positive decimal integer on line " + lineNumber + ".");
                if (size > ulong.MaxValue - start || address < start || address - start >= size)
                    throw new InvalidDataException("Invalid or noncontaining JIT code range on line " + lineNumber + ".");
                string name;
                try
                {
                    byte[] bytes = Convert.FromBase64String(fields[4]);
                    if (Convert.ToBase64String(bytes) != fields[4])
                        throw new FormatException("Noncanonical base64.");
                    name = StrictUtf8.GetString(bytes);
                }
                catch (Exception error) when (error is FormatException || error is DecoderFallbackException)
                {
                    throw new InvalidDataException("Invalid base64 UTF-8 JIT name on line " + lineNumber + ".", error);
                }
                if (name.Length == 0)
                    throw new InvalidDataException("An empty JIT name must be a miss on line " + lineNumber + ".");
                symbol = new JitSymbol(address, start, size, name);
            }
            else
                throw new InvalidDataException("Unknown JIT symbol status on line " + lineNumber + ".");
            if (!records.TryAdd(address, symbol))
                throw new InvalidDataException("Duplicate requested JIT address on line " + lineNumber + ".");
        }
        var sorted = records.Values.Where(s => s != null).OrderBy(s => s.CodeStart).ThenBy(s => s.CodeSize).ToArray();
        var ranges = new List<JitSymbol>(sorted.Length);
        foreach (var symbol in sorted)
        {
            if (ranges.Count > 0)
            {
                var previous = ranges[ranges.Count - 1];
                if (previous.CodeStart == symbol.CodeStart && previous.CodeSize == symbol.CodeSize && previous.Name == symbol.Name)
                    continue;
                if (symbol.CodeStart - previous.CodeStart < previous.CodeSize)
                    throw new InvalidDataException("Overlapping or conflicting JIT code ranges.");
            }
            ranges.Add(symbol);
        }
        return new JitSymbolMap(requestId, identity, traceIdentity, records, ranges.ToArray());
    }

    private static DateTimeOffset ParseUtc(string value, string field)
    {
        bool validShape = value.Length == 20 || (value.Length >= 22 && value.Length <= 28 && value[19] == '.');
        if (!validShape || !value.EndsWith("Z", StringComparison.Ordinal) ||
            !DateTimeOffset.TryParseExact(value, UtcFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
            throw new InvalidDataException("JIT sidecar " + field + " must be an ISO UTC timestamp ending in Z.");
        return utc;
    }

    private static ulong ParseAddress(string value, string field)
    {
        if (value.Length != 18 || !value.StartsWith("0x", StringComparison.Ordinal) ||
            !ulong.TryParse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong address) || address == 0)
            throw new InvalidDataException("JIT sidecar " + field + " must be a nonzero 0x address with 16 hex digits.");
        return address;
    }
}
