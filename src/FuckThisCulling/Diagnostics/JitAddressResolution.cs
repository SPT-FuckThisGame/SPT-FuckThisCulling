using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using EFT;

namespace FuckThisCulling.Diagnostics;

internal sealed class JitAddressResolution
{
    private const string MonoDll = "mono-2.0-bdwgc.dll";
    private const string SupportedMonoSha256 = "6974c5412ecc9f016aba74c796c6a0d071e3ad759e7268c50a9043e8b198cbb2";
    private const int JitAddressesPerUpdate = 32;
    private static readonly CultureInfo JitCulture = CultureInfo.InvariantCulture;
    private static readonly Encoding JitUtf8 = new UTF8Encoding(false, true);

    private readonly Func<Benchmark> _benchmark;
    private readonly StatusNotice _notice;
    private bool _resolveRequested;
    private JitResolution _resolution;
    private DateTime _requestsNotBeforeUtc;

    private sealed class JitResolution
    {
        internal string RequestId, ImageName, FirstSampleUtc, LastSampleUtc, ProcessStartUtc, Output, Temporary;
        internal int ProcessId, Next, Resolved;
        internal ulong[] Addresses;
        internal IntPtr Domain;
        internal GameWorld World;
        internal StreamWriter Writer;
    }

    [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern IntPtr mono_domain_get();
    [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern IntPtr mono_jit_info_table_find(IntPtr domain, IntPtr address);
    [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern IntPtr mono_jit_info_get_code_start(IntPtr jitInfo);
    [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int mono_jit_info_get_code_size(IntPtr jitInfo);
    [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern IntPtr mono_jit_info_get_method(IntPtr jitInfo);
    [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern IntPtr mono_method_full_name(IntPtr method, int includeSignature);
    [DllImport(MonoDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void mono_free(IntPtr allocation);

    internal JitAddressResolution(Func<Benchmark> benchmark, StatusNotice notice)
    {
        _benchmark = benchmark;
        _notice = notice;
    }

    internal void Request() => _resolveRequested = true;

    // Called only from ordinary Update (after the menu's pending action), never by the menu drawer.
    // This owns its exception boundary: diagnostic failures must not reset Hi-Z.
    // Update never runs on a disabled or destroyed plugin, so the old shutting-down/disabled refusal is unreachable here;
    // OnDisable/OnDestroy call Invalidate, which drops the request and any in-flight response.
    internal void Advance(GameWorld trackedWorld, RaidState raid)
    {
        if (!_resolveRequested && _resolution == null)
            return;
        try
        {
            bool requested = _resolveRequested;
            _resolveRequested = false;
            var benchmark = _benchmark();
            if (benchmark?.Active == true || benchmark?.MatchedActive == true)
                throw new InvalidOperationException("stop the benchmark and WPR capture before resolving JIT addresses");
            if (!raid.TryLiveRaid(out var current, out var status) || status != GameStatus.Started || !ReferenceEquals(current, trackedWorld))
                throw new InvalidOperationException("the captured raid/domain must still be live; do not resolve after raid teardown");
            if (_resolution == null && requested)
                Start(current);
            var state = _resolution;
            if (state == null)
                return;
            if (!ReferenceEquals(state.World, current) || mono_domain_get() != state.Domain)
                throw new InvalidOperationException("raid or managed domain changed during JIT resolution");
            int end = Math.Min(state.Addresses.Length, state.Next + JitAddressesPerUpdate);
            while (state.Next < end)
            {
                ulong address = state.Addresses[state.Next];
                if (TryResolveJitAddress(state.Domain, address, out ulong start, out int size, out string name))
                {
                    state.Writer.WriteLine(JitAddress(address) + "\tok\t" + JitAddress(start) + "\t" + size.ToString(JitCulture) + "\t" +
                        Convert.ToBase64String(JitUtf8.GetBytes(name)));
                    state.Resolved++;
                }
                else
                    state.Writer.WriteLine(JitAddress(address) + "\tmiss\t\t\t");
                state.Next++;
            }
            if (state.Next != state.Addresses.Length)
                return;
            state.Writer.Dispose();
            state.Writer = null;
            // The destination is never visible until every response is complete.
            File.Move(state.Temporary, state.Output);
            _resolution = null;
            _notice.Report("Hi-Z JIT resolve: requested=" + state.Addresses.Length.ToString(JitCulture) + " resolved=" + state.Resolved.ToString(JitCulture) +
                " output=" + state.Output);
        }
        catch (Exception error)
        {
            Abandon();
            Log.Warning("Hi-Z JIT resolve: " + error.GetType().Name + ": " + error.Message.Replace('\r', ' ').Replace('\n', ' '));
        }
    }

    // Lifecycle calls never invoke Mono and never propagate diagnostic I/O errors.
    internal void Invalidate()
    {
        _requestsNotBeforeUtc = DateTime.UtcNow;
        bool active = _resolveRequested || _resolution != null;
        Abandon();
        if (active)
            Log.Warning("Hi-Z JIT resolve: abandoned because the raid/domain or plugin lifetime changed");
    }

    private void Start(GameWorld current)
    {
        if (IntPtr.Size != 8)
            throw new NotSupportedException("JIT resolution requires the supported x64 Mono runtime");
        string captures = ModPaths.EnsureCaptures();
        string request = Path.Combine(captures, "jit-addresses.request.tsv");
        if (!File.Exists(request))
            throw new FileNotFoundException("request file not found", request);
        if (File.GetLastWriteTimeUtc(request) < _requestsNotBeforeUtc)
            throw new InvalidOperationException("request predates raid/domain teardown; capture and export again in the current live raid");
        var lines = File.ReadAllLines(request, JitUtf8);
        if (lines.Length < 7 || lines[0] != "#ftc-jit-request-v1" || lines[6] != "address")
            throw new InvalidDataException("expected ftc-jit-request-v1 metadata and address header");
        string requestId = JitMetadata(lines[1], "requestId");
        if (!Guid.TryParseExact(requestId, "N", out _))
            throw new InvalidDataException("requestId must be a GUID in N form");
        if (!int.TryParse(JitMetadata(lines[2], "processId"), NumberStyles.None, JitCulture, out int processId) || processId <= 0)
            throw new InvalidDataException("invalid request processId");
        string imageName = JitMetadata(lines[3], "imageName");
        string firstSampleText = JitMetadata(lines[4], "firstSampleUtc");
        string lastSampleText = JitMetadata(lines[5], "lastSampleUtc");
        DateTime firstSample = JitUtcInstant(firstSampleText, "firstSampleUtc");
        DateTime lastSample = JitUtcInstant(lastSampleText, "lastSampleUtc");
        if (lastSample < firstSample)
            throw new InvalidDataException("lastSampleUtc precedes firstSampleUtc");
        string processStartText;
        using (var process = Process.GetCurrentProcess())
        {
            DateTime processStart = process.StartTime.ToUniversalTime();
            if (process.Id != processId || processStart >= firstSample ||
                !string.Equals(Path.GetFileName(process.MainModule.FileName), imageName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("request does not identify this live game process (PID/image must match and process start must precede the trace's first sample)");
            // A still-live matching PID that predates the trace cannot have
            // been reused since these samples, even if ETW lacks CreateTime.
            processStartText = processStart.ToString("O", JitCulture);
            VerifyJitRuntime(process);
        }
        var addresses = new List<ulong>();
        var seen = new HashSet<ulong>();
        for (int i = 7; i < lines.Length; i++)
        {
            string text = lines[i];
            if (text.Length != 18 || !text.StartsWith("0x", StringComparison.Ordinal) ||
                !ulong.TryParse(text.Substring(2), NumberStyles.AllowHexSpecifier, JitCulture, out ulong address) || address == 0)
                throw new InvalidDataException("invalid nonzero x64 address at request line " + (i + 1).ToString(JitCulture));
            if (seen.Add(address))
                addresses.Add(address);
        }
        // Identity, request syntax and runtime checks all precede the first Mono call.
        IntPtr domain = mono_domain_get();
        if (domain == IntPtr.Zero)
            throw new InvalidOperationException("current Mono domain is unavailable");
        string output = Path.Combine(captures, "jit-addresses." + requestId + ".symbols.tsv");
        if (File.Exists(output))
            throw new IOException("symbol response already exists: " + output);
        var state = new JitResolution
        {
            RequestId = requestId,
            ProcessId = processId,
            ImageName = imageName,
            FirstSampleUtc = firstSampleText,
            LastSampleUtc = lastSampleText,
            ProcessStartUtc = processStartText,
            Addresses = addresses.ToArray(),
            Domain = domain,
            World = current,
            Output = output,
            Temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp"
        };
        _resolution = state;
        state.Writer = new StreamWriter(new FileStream(state.Temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None), JitUtf8) { NewLine = "\n" };
        state.Writer.WriteLine("#ftc-jit-symbols-v1");
        state.Writer.WriteLine("#requestId=" + state.RequestId);
        state.Writer.WriteLine("#processId=" + state.ProcessId.ToString(JitCulture));
        state.Writer.WriteLine("#imageName=" + state.ImageName);
        state.Writer.WriteLine("#firstSampleUtc=" + state.FirstSampleUtc);
        state.Writer.WriteLine("#lastSampleUtc=" + state.LastSampleUtc);
        state.Writer.WriteLine("#processStartUtc=" + state.ProcessStartUtc);
        state.Writer.WriteLine("#capturedUtc=" + DateTime.UtcNow.ToString("O", JitCulture));
        state.Writer.WriteLine("#domain=" + JitAddress(unchecked((ulong)domain.ToInt64())));
        state.Writer.WriteLine("address\tstatus\tcodeStart\tcodeSize\tnameBase64");
    }

    private void Abandon()
    {
        _resolveRequested = false;
        var state = _resolution;
        _resolution = null;
        if (state == null)
            return;
        try
        {
            state.Writer?.Dispose();
        }
        catch (Exception error)
        {
            Log.InfoOnce("jit-abandon-writer", "Hi-Z JIT resolve: closing the abandoned response writer failed (" + error.GetType().Name + ": " + error.Message + ")");
        }
        try
        {
            if (state.Temporary != null && File.Exists(state.Temporary))
                File.Delete(state.Temporary);
        }
        catch (Exception error)
        {
            Log.InfoOnce("jit-abandon-temp", "Hi-Z JIT resolve: deleting the abandoned temporary response failed (" + error.GetType().Name + ": " + error.Message + ")");
        }
    }

    private static string JitMetadata(string line, string key)
    {
        string prefix = "#" + key + "=";
        if (!line.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException("missing request metadata: " + key);
        return line.Substring(prefix.Length);
    }
    private static DateTime JitUtcInstant(string text, string key)
    {
        if (!DateTime.TryParseExact(text, "O", JitCulture, DateTimeStyles.RoundtripKind, out var instant) || instant.Kind != DateTimeKind.Utc)
            throw new InvalidDataException(key + " must be an ISO round-trip UTC instant");
        return instant;
    }
    private static string JitAddress(ulong value) => "0x" + value.ToString("X16", JitCulture);

    private static void VerifyJitRuntime(Process process)
    {
        foreach (ProcessModule module in process.Modules)
        {
            if (!string.Equals(module.ModuleName, MonoDll, StringComparison.OrdinalIgnoreCase))
                continue;
            using (var stream = File.OpenRead(module.FileName))
            using (var hash = SHA256.Create())
            {
                string actual = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
                if (!string.Equals(actual, SupportedMonoSha256, StringComparison.OrdinalIgnoreCase))
                    throw new NotSupportedException("Mono runtime differs from the verified EFT runtime; JIT diagnostic refused");
            }
            return;
        }
        throw new DllNotFoundException("the verified " + MonoDll + " is not loaded");
    }

    private static bool TryResolveJitAddress(IntPtr domain, ulong address, out ulong start, out int size, out string name)
    {
        start = 0;
        size = 0;
        name = null;
        IntPtr info = mono_jit_info_table_find(domain, new IntPtr(unchecked((long)address)));
        if (info == IntPtr.Zero)
            return false;
        IntPtr code = mono_jit_info_get_code_start(info);
        size = mono_jit_info_get_code_size(info);
        if (code == IntPtr.Zero || size <= 0)
            return false;
        start = unchecked((ulong)code.ToInt64());
        if (start > ulong.MaxValue - (ulong)size || address < start || address - start >= (ulong)size)
            return false;
        IntPtr method = mono_jit_info_get_method(info);
        if (method == IntPtr.Zero)
            return false;
        IntPtr allocation = mono_method_full_name(method, 1);
        if (allocation == IntPtr.Zero)
            return false;
        try
        {
            int length = 0;
            while (Marshal.ReadByte(allocation, length) != 0)
                length = checked(length + 1);
            var bytes = new byte[length];
            Marshal.Copy(allocation, bytes, 0, length);
            name = JitUtf8.GetString(bytes);
            return name.Length != 0;
        }
        finally
        {
            mono_free(allocation);
        }
    }
}
