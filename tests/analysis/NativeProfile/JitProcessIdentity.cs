using System;

namespace FuckThisCulling.NativeProfile;

internal sealed record JitProcessIdentity(int ProcessId, DateTimeOffset? ProcessStartUtc);
