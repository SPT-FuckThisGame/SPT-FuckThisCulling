namespace FuckThisCulling.NativeProfile;

internal sealed record JitSymbol(ulong Address, ulong CodeStart, ulong CodeSize, string Name);
