namespace FuckThisCulling.Engine;

// Ordered exactly like the existing short-circuit policy. Native visibility is a separate axis.
internal enum AuditReason
{
    Eligible, Retired, MissingRenderer, Proxy, Sky, Player, UnknownDriver, NativeGlass, Window, Loot, Movable, Inactive, Layer, Policy
}
