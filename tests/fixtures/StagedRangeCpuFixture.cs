// CPU-only bridge snippet. A per-word set of actual legacy full caches is the
// parity oracle: linear ranges use Update; sparse ranges use UpdateGpuMask.
// This deliberately preserves and separately reports their known tiny-history
// divergence instead of changing the pre-existing approximate-hide policy.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));var type=assembly.GetType("FuckThisCulling.VisibilityDeltaCache",true);
object Call(object o,string name,params object[] args){var method=type.GetMethod(name,flags);var parameters=method.GetParameters();if(args.Length<parameters.Length){int supplied=args.Length;Array.Resize(ref args,parameters.Length);for(int i=supplied;i<args.Length;i++)args[i]=parameters[i].DefaultValue;}return method.Invoke(o,args);}
object Get(object o,string name){var p=type.GetProperty(name,flags);return p!=null?p.GetValue(o):type.GetField(name,flags).GetValue(o);}
object Cache(int count){var c=Activator.CreateInstance(type,flags,null,new object[]{count},null);Call(c,"EnableActionFiltering");Call(c,"SetTinyHoleFiltering",true);return c;}
int checks=0;void Check(bool okay,string label){checks++;if(!okay)throw new Exception("STAGED_RANGE_CPU_FAIL "+label);}
bool Dirty(uint a,uint b){if(((a^b)&0x03030303u)!=0)return true;for(int q=0;q<4;q++){uint x=(a>>(q*8))&255u,y=(b>>(q*8))&255u;if(x!=y&&(x>>2==33||y>>2==33))return true;}return false;}
foreach(int count in new[]{0,1,5,127,128,129,257,513,1031})foreach(int cadence in new[]{1,2,3,4})foreach(bool strided in new[]{false,true})
{
    int words=(count+3)/4,groups=(words+31)/32,slices=Math.Min(cadence,Math.Max(1,groups));var cache=Cache(count);var oracle=new object[words];for(int w=0;w<words;w++)oracle[w]=Cache(Math.Min(4,count-w*4));
    var raw=new uint[words];var gpu=new uint[words];
    int CohortLength(int slice,int stride){int length=0;for(int g=slice;g<groups;g+=stride)length+=Math.Min(32,words-g*32);return length;}
    void Lane(string name,int index,params object[] values)
    {
        if(index<0||index>=count)return;var args=new object[values.Length+1];args[0]=index;Array.Copy(values,0,args,1,values.Length);Call(cache,name,args);args[0]=index&3;Call(oracle[index/4],name,args);
    }
    for(int i=0;i<count;i++)Lane("Configure",i,(byte)(i%3),true);
    void Verify(int first,int length,bool useMask,string label,bool full=false,int stride=1)
    {
        int maskCount=(length+31)/32,maskOffset=5+length;var packet=new uint[maskOffset+maskCount];int Global(int local)=>first+(local/32)*32*stride+(local&31);
        for(int local=0;local<length;local++){int word=Global(local);packet[4+local]=raw[word];if(Dirty(raw[word],gpu[word]))packet[maskOffset+local/32]|=1u<<(local&31);}
        // Repairs also request evaluation of the same raw word in the full GPU
        // oracle. Mirror their current/previous bits before the subject decode.
        var repairs=(uint[])Get(cache,"gpuRepairs");var previousRepairs=(uint[])Get(cache,"previousGpuRepairs");var repairBits=new bool[length];for(int local=0;local<length;local++){int w=Global(local);repairBits[local]=((repairs[w/32]|previousRepairs[w/32])&(1u<<(w&31)))!=0;}
        bool gpuUsed=false;if(full)Call(cache,"Update",packet,4);else gpuUsed=(bool)Call(cache,"UpdateRange",packet,first,length,useMask?maskOffset:-1,stride);
        Check(!gpuUsed||useMask,label+" sparse requires mask");if(!full){Check(((int)Get(cache,"LastScanMode")==2)==gpuUsed,label+" sparse result/mode agreement");Check(gpuUsed?(int)Get(cache,"ScannedWords")<=length:(int)Get(cache,"ScannedWords")==length,label+" range-only scan bound");}
        var indices=new List<int>();var before=new List<byte>();var after=new List<byte>();int rawChanges=0;
        for(int local=0;local<length;local++)
        {
            int word=Global(local);var reference=oracle[word];var single=new uint[]{0,0,0,0,raw[word],0,((packet[maskOffset+local/32]>>(local&31))&1u)|(repairBits[local]?1u:0u)};
            if(gpuUsed)Call(reference,"UpdateGpuMask",single,6,4);else Call(reference,"Update",single,4);
            int changed=(int)Get(reference,"ChangedCount");rawChanges+=(int)Get(reference,"RawChangedCount");var ri=(int[])Get(reference,"ChangedIndices");var rp=(byte[])Get(reference,"PreviousStates");var rc=(byte[])Get(reference,"CurrentStates");
            for(int i=0;i<changed;i++){indices.Add(word*4+ri[i]);before.Add(rp[i]);after.Add(rc[i]);}
            gpu[word]=raw[word];
        }
        Check((int)Get(cache,"ChangedCount")==indices.Count,label+" action count");Check((int)Get(cache,"RawChangedCount")==rawChanges,label+" raw count");var actual=(int[])Get(cache,"ChangedIndices");var old=(byte[])Get(cache,"PreviousStates");var next=(byte[])Get(cache,"CurrentStates");for(int i=0;i<indices.Count;i++)Check(actual[i]==indices[i]&&old[i]==before[i]&&next[i]==after[i],label+" exact legacy event "+i);
        var frustum=(int[])Get(cache,"FrustumCounts");int held=0;var expectedCounts=new int[3];for(int w=0;w<words;w++){var f=(int[])Get(oracle[w],"FrustumCounts");for(int k=0;k<3;k++)expectedCounts[k]+=f[k];held+=(int)Get(oracle[w],"TinyHoleHeldVisible");}
        for(int k=0;k<3;k++)Check(frustum[k]==expectedCounts[k],label+" frustum "+k);Check((int)Get(cache,"TinyHoleHeldVisible")==held,label+" tiny held");for(int i=0;i<count;i++)Check((byte)Call(cache,"GetRawState",i)==(byte)Call(oracle[i/4],"GetRawState",i&3),label+" canonical/unseen "+i);
    }
    int initialStride=strided?slices:1,initialLength=strided?CohortLength(0,slices):Math.Min(words,32);Verify(0,initialLength,false,"partial initial",false,initialStride);Verify(0,words,false,"partial to full",true);
    for(int cycle=0;cycle<8;cycle++)
    {
        for(int i=0;i<count;i++){uint value=(uint)((i*13+cycle*7)%4);if(i%3==0&&cycle%4==0)value=133;else if(i%3==0&&cycle%4==1)value=0;else if(i%3==0&&cycle%4==2)value=133;int shift=(i&3)*8;raw[i/4]=(raw[i/4]&~(255u<<shift))|(value<<shift);}
        Lane("SetOwned",0,(cycle&1)==0);Lane("SetOcclusionIgnored",Math.Min(130,count-1),cycle%3==0);Lane("Invalidate",Math.Min(260,count-1));if(cycle==3)Lane("Configure",count-1,(byte)2,false);if(cycle==4)Lane("Configure",count-1,(byte)1,true);
        var needsFull=new bool[slices];if(cycle==5){Array.Copy(raw,gpu,words);for(int s=0;s<slices;s++)needsFull[s]=true;}
        for(int slice=0;slice<slices;slice++)
        {
            int first=strided?slice*32:groups*slice/slices*32,end=Math.Min(words,groups*(slice+1)/slices*32),stride=strided?slices:1,length=strided?CohortLength(slice,slices):end-first;
            Verify(first,length,cycle>0&&!needsFull[slice],"N="+cadence+" stride="+stride+" cycle="+cycle+" slice="+slice,false,stride);needsFull[slice]=false;Call(cache,"AdvanceGpuRepairsRange",first,length,stride);
            if(slice+1<slices&&count>0){int late=Math.Min(count-1,(strided?(slice+1)*32:end)*4);Lane("Invalidate",late);Lane("SetOwned",late,true);}
        }
        Verify(0,words,false,"legacy full API after partial cycle",true);
    }
    Call(cache,"Reset");foreach(var c in oracle)Call(c,"Reset");Verify(0,initialLength,true,"reset partial",false,initialStride);Verify(0,words,false,"reset partial to full",true);
    Call(cache,"PrimeOutside");foreach(var c in oracle)Call(c,"PrimeOutside");Verify(0,words,false,"prime outside full",true);
    if(words>32)
    {
        Verify(0,words,false,"repair baseline",true);Call(cache,"AdvanceGpuRepairs");Call(cache,"AdvanceGpuRepairs");Call(cache,"MarkGpuRepair",128);Call(cache,"AdvanceGpuRepairsRange",0,32);
        Verify(32,Math.Min(32,words-32),true,"unprocessed repair preserved");Check((int)Get(cache,"LastRepairWords")==1,"current repair survives other range");Call(cache,"AdvanceGpuRepairsRange",32,Math.Min(32,words-32));Call(cache,"AdvanceGpuRepairsRange",0,32);Verify(32,Math.Min(32,words-32),true,"previous repair preserved");Check((int)Get(cache,"LastRepairWords")==1,"previous repair survives other range");
    }
    if(words>64)
    {
        Call(cache,"AdvanceGpuRepairs");Call(cache,"AdvanceGpuRepairs");Call(cache,"MarkGpuRepair",128);int length=32+Math.Min(32,words-64);Call(cache,"AdvanceGpuRepairsRange",0,length,2);
        Verify(32,Math.Min(32,words-32),true,"strided repair gap preserved");Check((int)Get(cache,"LastRepairWords")==1,"strided rotation preserves skipped group current repair");Call(cache,"AdvanceGpuRepairsRange",32,Math.Min(32,words-32));Call(cache,"AdvanceGpuRepairsRange",0,length,2);Verify(32,Math.Min(32,words-32),true,"strided previous repair gap preserved");Check((int)Get(cache,"LastRepairWords")==1,"strided rotation preserves skipped group previous repair");
    }
}
{
    const int words=512;int maskOffset=5+words;var packet=new uint[maskOffset+words/32];var cache=Cache(words*4);Call(cache,"UpdateRange",packet,0,32,-1);
    for(int w=0;w<words;w++)packet[4+w]=0x01010101u;Check(!(bool)Call(cache,"UpdateGpuMask",packet,maskOffset,4),"partial to full GPU API rejects sparse uninitialized registry");for(int i=0;i<words*4;i++)Check((byte)Call(cache,"GetRawState",i)==1,"full GPU API initializes unseen lane "+i);
    for(int w=0;w<words;w++)packet[4+w]=0;for(int g=0;g<words/32;g++)packet[maskOffset+g]=uint.MaxValue;Check(!(bool)Call(cache,"UpdateRange",packet,0,words,maskOffset)&&(int)Get(cache,"LastScanMode")==3&&(int)Get(cache,"ScannedWords")==words,"dense bitmap linear fallback");for(int g=0;g<words/32;g++)packet[maskOffset+g]=0;Check((bool)Call(cache,"UpdateRange",packet,0,words,maskOffset)&&(int)Get(cache,"LastScanMode")==2&&(int)Get(cache,"ScannedWords")==0,"empty synchronized sparse bitmap");
}
// Bounded legacy issue, intentionally NOT fixed by staged scheduling: linear
// Update skips a same-state reason33->definite1 history reset; UpdateGpuMask
// evaluates a GPU-marked reason exit. The two paths therefore differ below.
{
    var linear=Cache(1);var sparse=Cache(1);var rangeLinear=Cache(1);var rangeSparse=Cache(1);foreach(var c in new[]{linear,sparse,rangeLinear,rangeSparse})Call(c,"Configure",0,(byte)0,true);uint prior=0;
    foreach(uint raw in new uint[]{133,1,0,133}){var packet=new uint[]{0,0,0,0,raw,0,Dirty(raw,prior)?1u:0u};Call(linear,"Update",packet,4);Call(sparse,"UpdateGpuMask",packet,6,4);Call(rangeLinear,"UpdateRange",packet,0,1,-1);Call(rangeSparse,"UpdateRange",packet,0,1,6);Check((byte)Call(rangeLinear,"GetRawState",0)==(byte)Call(linear,"GetRawState",0),"bounded legacy linear parity");Check((byte)Call(rangeSparse,"GetRawState",0)==(byte)Call(sparse,"GetRawState",0),"bounded legacy GPU sparse parity");prior=raw;}
    Check((byte)Call(linear,"GetRawState",0)==0&&(byte)Call(sparse,"GetRawState",0)==1,"documented bounded legacy tiny-history divergence remains unchanged");
}
string result="STAGED_RANGE_CPU_PASS checks="+checks+"; actual runtime range cache vs corresponding legacy full APIs per packed word; N1..4 contiguous/interleaved cohorts, zero/tails, repeated cycles, partial/full/reset/prime, ownership/ignore/force, unprocessed partitions, repairs/dense/sparse modes. LEGACY_TINY_HISTORY_LINEAR_GPU_DIVERGENCE_PRESERVED: reason33->definite1->visible0->reason33 yields linear0 versus GPU-sparse1; staged paths match their respective old APIs. No GPU/frame/performance claim.";
System.IO.Directory.CreateDirectory("@@OUT@@");System.IO.File.WriteAllText("@@OUT@@/staged-range-cpu.txt",result);return result;
