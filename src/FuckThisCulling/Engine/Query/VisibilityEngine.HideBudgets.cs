using System;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    internal int EffectiveHideBudget
    {
        get
        {
            int budget = _host.HideBudget?.Value ?? SettingDefaults.MaxNewHidesPerFrame;
            if (HideWarmupActive)
                budget = Math.Max(budget, _host.StartupMaxNewHidesPerFrame?.Value ?? SettingDefaults.StartupMaxNewHidesPerFrame);
            return budget;
        }
    }
    // Queue entries examined per frame; never below the effective hide budget so a hide-budget increase is never throttled by visits.
    internal int EffectiveQueueVisitBudget => Math.Max(_host.HideQueueVisitBudget?.Value ?? SettingDefaults.MaxHideQueueVisitsPerFrame, EffectiveHideBudget);
}
