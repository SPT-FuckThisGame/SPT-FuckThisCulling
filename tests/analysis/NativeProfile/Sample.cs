using System;

namespace FuckThisCulling.NativeProfile;

internal sealed record Sample(DateTimeOffset Time, int ThreadId, double WeightMs, string[] Functions, string[] Modules);
