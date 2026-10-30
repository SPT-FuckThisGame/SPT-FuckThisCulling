using System;
using System.Collections.Generic;

namespace FuckThisCulling.UnitTests
{
    internal static class DeltaCacheTests
    {
        sealed class Consumer
        {
            internal readonly string Name;internal readonly VisibilityDeltaCache Cache;internal readonly DeltaCacheReference Reference;
            internal readonly uint[] Previous;internal readonly bool[] NeedsBaseline;internal readonly int Stride;
            internal Consumer(string name,int count,bool actions,int stride=1,bool tiny=false)
            {
                Name=name;Cache=new VisibilityDeltaCache(count);Reference=new DeltaCacheReference(count,actions,tiny);
                Previous=new uint[(count+3)/4];NeedsBaseline=new bool[Previous.Length];Stride=stride;
                if(actions)Cache.EnableActionFiltering();if(tiny)Cache.SetTinyHoleFiltering(true);
            }
        }
        static void Configure(Consumer[] consumers,int index,byte kind,bool eligible)
        {foreach(var c in consumers){c.Cache.Configure(index,kind,eligible);c.Reference.Configure(index,kind,eligible);}}
        static void Own(Consumer[] consumers,int index,bool owned)
        {foreach(var c in consumers){c.Cache.SetOwned(index,owned);c.Reference.SetOwned(index,owned);}}
        static void Setup(Random random,int count,Consumer[] consumers)
        {
            for(int i=0;i<count;i++)
            {Configure(consumers,i,(byte)random.Next(3),random.NextDouble()<.7);if(random.NextDouble()<.3)Own(consumers,i,true);}
        }
        // 0 = no baseline change, 1 = reset, 2 = outside-prime.
        static int MutateMetadata(Random random,int count,Consumer[] consumers,HashSet<int> pending=null,int cap=int.MaxValue)
        {
            if(count!=0&&random.NextDouble()<.15)
                for(int n=random.Next(1,9);n>0;n--)
                {
                    int index=random.Next(count);
                    if(pending!=null&&!pending.Contains(index/4)&&pending.Count>=cap)continue;
                    pending?.Add(index/4);
                    switch(random.Next(4))
                    {
                        case 0:Configure(consumers,index,(byte)random.Next(5),random.NextDouble()<.7);break;
                        case 1:Own(consumers,index,random.Next(2)==0);break;
                        case 2:bool ignored=random.Next(2)==0;foreach(var c in consumers){c.Cache.SetOcclusionIgnored(index,ignored);c.Reference.SetOcclusionIgnored(index,ignored);}break;
                        default:foreach(var c in consumers){c.Cache.Invalidate(index);c.Reference.Invalidate(index);}break;
                    }
                }
            int baseline=random.NextDouble()<.02?1:0;
            if(baseline==1)foreach(var c in consumers){c.Cache.Reset();c.Reference.Reset();}
            if(random.NextDouble()<.02)
            {foreach(var c in consumers){c.Cache.PrimeOutside();c.Reference.PrimeOutside();}baseline=2;}
            if(baseline!=0)pending?.Clear();
            return baseline;
        }
        static void MutateRaw(Random random,byte[] raw,bool tiny,int cap=int.MaxValue,HashSet<int> pending=null)
        {
            if(raw.Length==0)return;
            int[] options={0,1,5,raw.Length/10,raw.Length};int mutations=Math.Min(cap,options[random.Next(options.Length)]);
            int[] reasons={0,33,5,40};
            for(int n=0;n<mutations;n++)
            {
                int index=random.Next(raw.Length),state=random.Next(4),reason=tiny?reasons[random.Next(4)]:random.Next(63);
                if(pending!=null&&!pending.Contains(index/4)&&pending.Count>=cap)continue;
                pending?.Add(index/4);
                if(!tiny&&reason>=33)reason++;
                raw[index]=(byte)(state+4*reason);
            }
        }
        static uint[] Pack(byte[] raw)
        {
            var result=new uint[(raw.Length+3)/4];
            for(int i=0;i<raw.Length;i++)result[i/4]|=(uint)raw[i]<<((i%4)*8);
            return result;
        }
        static List<int> Scope(int words,int stride,int cohort)
        {
            var result=new List<int>();
            for(int group=cohort;group*32<words;group+=stride)
                for(int j=0;j<Math.Min(32,words-group*32);j++)result.Add(group*32+j);
            return result;
        }
        static uint[] Packet(Random random,uint[] words,uint[] previous,IReadOnlyList<int> scope,int count,int token,int predecessor,bool full=false,int extraCap=int.MaxValue,bool[] baseline=null)
        {
            int length=scope.Count,maskOffset=4+length+1;var packet=new uint[maskOffset+(length+31)/32];
            packet[0]=packet[1]=(uint)count;packet[3]=(uint)token;packet[4+length]=unchecked((uint)predecessor);
            int extras=0;
            for(int local=0;local<length;local++)
            {
                int word=scope[local];packet[4+local]=words[word];
                bool changed=(full?words[word]:words[word]&0x03030303u)!=(full?previous[word]:previous[word]&0x03030303u);
                bool extra=random.NextDouble()<.05&&extras<extraCap;if(extra)extras++;
                if(changed||extra||(baseline!=null&&baseline[word]))packet[maskOffset+local/32]|=1u<<(local%32);
            }
            return packet;
        }
        static string Difference(Consumer consumer,int count)
        {
            var cache=consumer.Cache;var reference=consumer.Reference;
            int shared=Math.Min(cache.ChangedCount,reference.Changes.Count);
            for(int n=0;n<shared;n++)
            {
                var change=reference.Changes[n];
                if(cache.ChangedIndices[n]!=change.Index)return $"index[{n}] expected={change.Index} actual={cache.ChangedIndices[n]}";
                if(cache.PreviousStates[n]!=change.Previous)return $"index={change.Index} PreviousStates expected={change.Previous} actual={cache.PreviousStates[n]}";
                if(cache.CurrentStates[n]!=change.Current)return $"index={change.Index} CurrentStates expected={change.Current} actual={cache.CurrentStates[n]}";
            }
            if(cache.ChangedCount!=reference.Changes.Count)return $"index={shared} ChangedCount expected={reference.Changes.Count} actual={cache.ChangedCount}";
            if(cache.RawChangedCount!=reference.RawChangedCount)return $"index=none RawChangedCount expected={reference.RawChangedCount} actual={cache.RawChangedCount}";
            for(int kind=0;kind<3;kind++)if(cache.FrustumCounts[kind]!=reference.FrustumCounts[kind])return $"index=none FrustumCounts[{kind}] expected={reference.FrustumCounts[kind]} actual={cache.FrustumCounts[kind]}";
            for(int i=0;i<count;i++)if(cache.GetRawState(i)!=reference.GetRawState(i))return $"index={i} GetRawState expected={reference.GetRawState(i)} actual={cache.GetRawState(i)}";
            return null;
        }
        static void AssertConsumer(Consumer consumer,int count)
        {string difference=Difference(consumer,count);Program.Check(difference==null,consumer.Name+" "+difference);}
        internal static void Randomized()
        {
            int divergences=0;int[] counts={0,1,3,4,5,31,127,128,129,1023,1031,4100};
            foreach(int count in counts)for(int seed=1;seed<=60;seed++)
            {
                var random=new Random(seed);bool actions=seed%2==0;int words=(count+3)/4;
                var linear=new Consumer("L",count,actions);var masked=new Consumer("M",count,actions);
                var range=new Consumer("R",count,actions);var stride2=new Consumer("S2",count,actions,2);var stride3=new Consumer("S3",count,actions,3);
                var negative=new Consumer("M-prime",count,actions);Consumer[] consumers={linear,masked,range,stride2,stride3,negative};
                Setup(random,count,consumers);var raw=new byte[count];var generated=new uint[words];var all=Scope(words,1,0);
                int predecessor=-1,lastConsumedToken=-1;bool diverged=false;
                for(int step=0;step<40;step++)
                {
                    Program.Context=$"seed={seed} step={step} count={count}";
                    int baseline=MutateMetadata(random,count,consumers);
                    // Production resets the predecessor chain at the ownership baseline.
                    if(baseline!=0)
                    {lastConsumedToken=-1;foreach(var c in consumers)Array.Fill(c.NeedsBaseline,true);}
                    MutateRaw(random,raw,false);
                    if(count!=0&&random.NextDouble()<.05){int index=random.Next(count);foreach(var c in consumers)c.Cache.MarkGpuRepair(index);}
                    uint[] packed=Pack(raw);int token=step+1;
                    uint[] maskPacket=Packet(random,packed,generated,all,count,token,predecessor);
                    bool dropped=random.NextDouble()<.1;
                    if(!dropped)
                    {
                        foreach(var c in consumers)
                        {
                            var scope=c.Stride==1?all:Scope(words,c.Stride,step%c.Stride);
                            c.Reference.Consume(raw,scope);
                            if(c==linear)c.Cache.Update(maskPacket,4);
                            else if(c==masked)
                            {
                                c.Cache.AdvanceGpuRepairs();
                                bool chain=lastConsumedToken>=0&&predecessor==lastConsumedToken;
                                if(chain)c.Cache.UpdateGpuMask(maskPacket,4+words+1,4);else c.Cache.Update(maskPacket,4);
                            }
                            else if(c==negative)
                            {
                                var packet=Packet(random,packed,generated,all,count,token,predecessor,baseline:c.NeedsBaseline);
                                c.Cache.AdvanceGpuRepairs();c.Cache.UpdateGpuMask(packet,4+words+1,4);
                            }
                            else
                            {
                                var packet=Packet(random,packed,c.Previous,scope,count,token,predecessor,baseline:c.NeedsBaseline);
                                int first=scope.Count==0?0:scope[0];
                                c.Cache.AdvanceGpuRepairsRange(first,scope.Count,c.Stride);
                                c.Cache.UpdateRange(packet,first,scope.Count,4+scope.Count+1,c.Stride);
                            }
                            if(c==negative)diverged|=Difference(c,count)!=null;else AssertConsumer(c,count);
                            foreach(int word in scope){c.Previous[word]=packed[word];c.NeedsBaseline[word]=false;}
                        }
                        lastConsumedToken=token;
                    }
                    generated=packed;predecessor=token;
                }
                if(diverged)divergences++;
            }
            Program.Check(divergences>0,"index=none negative control did not detect predecessor gaps");
            Console.WriteLine($"DELTA_NEGATIVE_CONTROL divergences={divergences}");
        }
        internal static void TinyHoles()
        {
            foreach(int count in new[]{5,129,1031})for(int seed=1;seed<=40;seed++)
            {
                var random=new Random(seed);var consumer=new Consumer("tiny-sparse",count,seed%2==0,tiny:true);Consumer[] consumers={consumer};
                Setup(random,count,consumers);var raw=new byte[count];int words=(count+3)/4,budget=Math.Max(32,words/8);
                var all=Scope(words,1,0);var pendingRaw=new HashSet<int>();var pendingMetadata=new HashSet<int>();
                for(int step=0;step<40;step++)
                {
                    Program.Context=$"seed={seed} step={step} count={count} tiny";
                    int baseline=MutateMetadata(random,count,consumers,pendingMetadata,budget/4);
                    if(baseline==2)
                    {
                        // Prime establishes an outside baseline, not a consumed GPU packet.
                        // Match that producer baseline before exercising sparse updates.
                        Array.Fill(raw,(byte)3);Array.Copy(Pack(raw),consumer.Previous,words);pendingRaw.Clear();
                    }
                    bool initialized=consumer.Cache.GetRawState(0)!=255;
                    MutateRaw(random,raw,true,budget/4,pendingRaw);
                    if(random.NextDouble()<.05)
                    {
                        int index=random.Next(count),word=index/4;
                        if(pendingMetadata.Contains(word)||pendingMetadata.Count<budget/4)
                        {pendingMetadata.Add(word);consumer.Cache.MarkGpuRepair(index);}
                    }
                    uint[] packed=Pack(raw);
                    if(random.NextDouble()<.1)continue;
                    var packet=Packet(random,packed,consumer.Previous,all,count,step+1,step,full:true,extraCap:budget/4);
                    consumer.Reference.Consume(raw,all);consumer.Cache.AdvanceGpuRepairs();
                    consumer.Cache.UpdateGpuMask(packet,4+words+1,4);
                    AssertConsumer(consumer,count);
                    if(initialized)
                    {
                        Program.Check(consumer.Cache.LastScanMode==2,"tiny-sparse index=none LastScanMode expected=2 actual="+consumer.Cache.LastScanMode);
                        Program.Check(consumer.Cache.ScannedWords<=budget,"tiny-sparse index=none dirty word budget exceeded");
                    }
                    Array.Copy(packed,consumer.Previous,words);pendingRaw.Clear();pendingMetadata.Clear();
                }
            }
        }
        static void Throws<T>(Action action,string message=null) where T:Exception
        {
            try{action();}catch(T error){Program.Check(message==null||error.Message==message,"index=none exception message "+error.Message);return;}
            throw new InvalidOperationException(Program.Context+" index=none expected "+typeof(T).Name);
        }
        internal static void Bounds()
        {
            Program.Context="seed=deterministic step=bounds count=129";
            var cache=new VisibilityDeltaCache(129);
            Throws<ArgumentNullException>(()=>cache.Update(null));
            Throws<ArgumentException>(()=>cache.Update(new uint[4]));
            var tail=new uint[40];tail[39]=2;
            Throws<ArgumentException>(()=>cache.UpdateGpuMask(tail,38),"GPU mask exceeds packed capacity");
            Throws<ArgumentException>(()=>cache.UpdateRange(new uint[5],0,1));
        }
    }
}
