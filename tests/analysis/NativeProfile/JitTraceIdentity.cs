using System;

namespace FuckThisCulling.NativeProfile;

internal sealed record JitTraceIdentity(int ProcessId, string ImageName, DateTimeOffset FirstSampleUtc, DateTimeOffset LastSampleUtc);
