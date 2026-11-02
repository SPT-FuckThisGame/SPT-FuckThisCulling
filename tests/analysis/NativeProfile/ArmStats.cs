namespace FuckThisCulling.NativeProfile;

internal sealed class ArmStats
{
    internal Arm Arm;
    internal ScopeStats Main = new ScopeStats();
    internal ScopeStats All = new ScopeStats();
    internal ScopeStats Scope(bool main) => main ? Main : All;
}
