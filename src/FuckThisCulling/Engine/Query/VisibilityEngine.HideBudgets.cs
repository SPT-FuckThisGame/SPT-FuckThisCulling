using System;

namespace FuckThisCulling.Engine;

internal sealed partial class VisibilityEngine
{
    internal int EffectiveHideBudget
    {
        get
        {
            int budget = _settings.HideBudget.Value;
            if (HideWarmupActive)
                budget = Math.Max(budget, _settings.StartupMaxNewHidesPerFrame.Value);
            return budget;
        }
    }
    // Queue entries examined per frame; never below the effective hide budget so a hide-budget increase is never throttled by visits.
    internal int EffectiveQueueVisitBudget => Math.Max(_settings.HideQueueVisitBudget.Value, EffectiveHideBudget);
}
