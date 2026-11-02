using System;

namespace FuckThisCulling
{
    // UI-only, fixed storage. Counter deltas prevent retained timings and startup
    // ownership from being counted again on every display update.
    internal sealed class OverlayHistory
    {
        internal const double Window=30, Interval=.25;
        internal const int Capacity=120;
        internal struct Input
        {
            internal double Prepare,Consume,Callback,Gpu;
            internal long GpuSamples,Hides,Reveals,Writes,Accepted,Held,Submitted,Busy,Errors;
            internal int Hidden,PcHidden,Eligible,Age;
            internal bool Active,GpuEnabled,HasResult;
        }
        internal struct Bin
        {
            internal double Start,End,FrameMs,FramePeak,CpuMs,CpuPeak,GpuMs,Age;
            internal long Frames,GpuSamples,Hides,Reveals,Writes,Accepted,Held,Submitted,Busy,Errors,AgeSamples;
            internal float HiddenPercent;
            internal bool Active;
        }
        internal struct Summary
        {
            internal double Duration,FrameMs,FramePeak,CpuMs,CpuPeak,GpuPerQuery,Age,Hides,Reveals,Writes,HeldPercent,BusyPercent;
            internal long Frames,GpuSamples,Errors;
            internal int Hidden,PcHidden,Eligible;
            internal bool Active,GpuEnabled,HasAge;
        }
        readonly Bin[] bins=new Bin[Capacity];
        int head,count;
        bool started;
        double lastTime,bucketEnd;
        Bin bucket;
        Input previous,latest;
        internal int Count=>count;
        internal Bin Get(int index)=>bins[(head-count+index+Capacity)%Capacity];
        static bool Finite(double value)=>!double.IsNaN(value)&&!double.IsInfinity(value);
        static double Delta(double value,double prior)=>Finite(value)&&Finite(prior)&&value>=prior?value-prior:0;
        static long Delta(long value,long prior)=>value>=prior?value-prior:0;
        internal void Reset()
        {head=count=0;started=false;bucket=default(Bin);previous=latest=default(Input);}
        internal void Observe(double now,double frameMilliseconds,Input input)
        {
            if(!Finite(now))return;
            if(!started||now<lastTime||now-lastTime>Window)
            {
                Reset();started=true;bucketEnd=now+Interval;
                bucket.Start=now;previous=latest=input;lastTime=now;return;
            }
            while(now>=bucketEnd)
            {
                bucket.End=bucketEnd;bins[head]=bucket;head=(head+1)%Capacity;count=Math.Min(Capacity,count+1);
                bucket=new Bin{Start=bucketEnd};bucketEnd+=Interval;
            }
            double cpu=Delta(input.Prepare,previous.Prepare)+Delta(input.Consume,previous.Consume)+Delta(input.Callback,previous.Callback);
            bucket.Frames++;
            double frame=Finite(frameMilliseconds)&&frameMilliseconds>=0?frameMilliseconds:0;
            bucket.FrameMs+=frame;bucket.FramePeak=Math.Max(bucket.FramePeak,frame);
            bucket.CpuMs+=cpu;bucket.CpuPeak=Math.Max(bucket.CpuPeak,cpu);
            if(input.GpuEnabled&&Finite(input.Gpu)&&Finite(previous.Gpu))
            {bucket.GpuMs+=Delta(input.Gpu,previous.Gpu);bucket.GpuSamples+=Delta(input.GpuSamples,previous.GpuSamples);}
            bucket.Hides+=Delta(input.Hides,previous.Hides);bucket.Reveals+=Delta(input.Reveals,previous.Reveals);bucket.Writes+=Delta(input.Writes,previous.Writes);
            bucket.Accepted+=Delta(input.Accepted,previous.Accepted);bucket.Held+=Delta(input.Held,previous.Held);
            bucket.Submitted+=Delta(input.Submitted,previous.Submitted);bucket.Busy+=Delta(input.Busy,previous.Busy);bucket.Errors+=Delta(input.Errors,previous.Errors);
            if(input.HasResult&&input.Age>=0){bucket.Age+=input.Age;bucket.AgeSamples++;}
            bucket.Active=input.Active;
            bucket.HiddenPercent+=input.Eligible>0?(float)Math.Max(0,Math.Min(100,100.0*input.Hidden/input.Eligible)):0;
            previous=latest=input;lastTime=now;
        }
        internal Summary Summarize(double now,double seconds)
        {
            var summary=new Summary{Active=latest.Active,GpuEnabled=latest.GpuEnabled,Hidden=latest.Hidden,PcHidden=latest.PcHidden,Eligible=latest.Eligible};
            double cutoff=now-seconds,frame=0,cpu=0,gpu=0,age=0;
            long hides=0,reveals=0,writes=0,accepted=0,held=0,submitted=0,busy=0,ages=0;
            // The ring remains 30 seconds; text windows select only whole closed bins.
            for(int i=count-1;i>=0;i--)
            {
                var b=Get(i);if(b.Start<cutoff)break;if(b.End>now)continue;
                summary.Duration+=b.End-b.Start;
                summary.Frames+=b.Frames;frame+=b.FrameMs;summary.FramePeak=Math.Max(summary.FramePeak,b.FramePeak);cpu+=b.CpuMs;summary.CpuPeak=Math.Max(summary.CpuPeak,b.CpuPeak);
                gpu+=b.GpuMs;summary.GpuSamples+=b.GpuSamples;hides+=b.Hides;reveals+=b.Reveals;writes+=b.Writes;
                accepted+=b.Accepted;held+=b.Held;submitted+=b.Submitted;busy+=b.Busy;summary.Errors+=b.Errors;age+=b.Age;ages+=b.AgeSamples;
            }
            if(summary.Frames>0){summary.FrameMs=frame/summary.Frames;summary.CpuMs=cpu/summary.Frames;}
            if(summary.Duration>0){summary.Hides=hides/summary.Duration;summary.Reveals=reveals/summary.Duration;summary.Writes=writes/summary.Duration;}
            summary.GpuPerQuery=summary.GpuSamples>0?gpu/summary.GpuSamples:double.NaN;
            summary.HasAge=ages>0;summary.Age=ages>0?age/ages:0;
            summary.HeldPercent=accepted+held>0?100.0*held/(accepted+held):0;
            summary.BusyPercent=submitted+busy>0?100.0*busy/(submitted+busy):0;
            return summary;
        }
    }
}
