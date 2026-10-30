using System;

namespace FuckThisCulling
{
    internal sealed class StepCostHistogram
    {
        readonly long[] buckets=new long[32];
        internal long Count;
        internal double TotalMs,MaxMs;
        internal void Add(double ms)
        {
            double microseconds=ms*1000d;int bucket=0;
            while(bucket<31&&microseconds>=1d){bucket++;microseconds*=.5d;}
            buckets[bucket]++;Count++;TotalMs+=ms;if(ms>MaxMs)MaxMs=ms;
        }
        internal double PercentileMs(double p)
        {
            if(Count==0)return double.NaN;
            double target=Math.Ceiling(p*Count);long cumulative=0;
            for(int bucket=0;bucket<buckets.Length;bucket++)
            {
                cumulative+=buckets[bucket];
                if(cumulative>=target)return Math.Min(MaxMs,Math.Pow(2d,bucket)/1000d);
            }
            return MaxMs;
        }
    }
}
