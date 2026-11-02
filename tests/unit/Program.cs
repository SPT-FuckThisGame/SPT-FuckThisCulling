using System;
using System.Diagnostics;

namespace FuckThisCulling.UnitTests
{
    internal static class Program
    {
        static long checks;static int groups;
        internal static string Context="seed=none step=none count=none";
        internal static void Check(bool condition,string message)
        {
            checks++;
            if(!condition)throw new InvalidOperationException(Context+" "+message);
        }
        internal static void Group(Action tests) { tests();groups++; }
        static int Main()
        {
            var elapsed=Stopwatch.StartNew();
            try
            {
                Group(DeltaCacheTests.Randomized);
                Group(DeltaCacheTests.TinyHoles);
                Group(DeltaCacheTests.OwnedOutsideFlips);
                Group(DeltaCacheTests.BehindLanes);
                Group(DeltaCacheTests.VisibleReasons);
                Group(DeltaCacheTests.Bounds);
                Group(StepCostHistogramTests.Run);
                Group(ProfileAggregationTests.Run);
                Console.WriteLine($"UNIT_TESTS_PASS groups={groups} checks={checks} elapsedMs={elapsed.ElapsedMilliseconds}");
                return 0;
            }
            catch(Exception error) { Console.Error.WriteLine(error);return 1; }
        }
    }
}
