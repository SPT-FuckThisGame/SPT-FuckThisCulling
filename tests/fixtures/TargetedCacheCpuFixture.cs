// CPU-only reflection checks against the built production cache class; no Unity objects or GPU work.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var type=assembly.GetType("FuckThisCulling.VisibilityDeltaCache",true);
int checks=0;void Check(bool ok,string why){checks++;if(!ok)throw new Exception("Targeted cache fixture: "+why);}
object Call(object c,string method,params object[] args)=>type.GetMethod(method,flags).Invoke(c,args);
int Value(object c,string property)=>(int)type.GetProperty(property,flags).GetValue(c);
T Field<T>(object c,string name)=>(T)type.GetField(name,flags).GetValue(c);
object Cache(int n,bool configure=true)
{
    var c=Activator.CreateInstance(type,flags,null,new object[]{n},null);
    if(configure){for(int i=0;i<n;i++)Call(c,"Configure",i,(byte)(i%3),true);Call(c,"EnableActionFiltering");}
    return c;
}
uint[] Pack(byte[] states,int offset=4,int salt=0)
{
    var p=Enumerable.Repeat(0xFCFCFCFCu,offset+(states.Length+3)/4).ToArray();
    for(int i=0;i<states.Length;i++){int shift=(i&3)*8;p[offset+i/4]=(p[offset+i/4]&~(255u<<shift))|((uint)(states[i]|((i+salt)&63)<<2)<<shift);}return p;
}
void Update(object c,byte[] states,int actions,int raw,int words=-1,int offset=4)
{
    var p=Pack(states,offset,checks);var original=(uint[])p.Clone();Call(c,"Update",p,offset);
    Check(p.SequenceEqual(original),"immutable packed input");Check(Value(c,"ChangedCount")==actions,"action count expected "+actions+" actual "+Value(c,"ChangedCount"));
    Check(Value(c,"RawChangedCount")==raw,"raw count expected "+raw+" actual "+Value(c,"RawChangedCount"));
    Check(Value(c,"ScannedWords")==((states.Length+3)/4),"exact scanned word count");
    if(words>=0)Check(Value(c,"ExaminedWords")==words,"exact examined word count");
    for(int i=0;i<states.Length;i++)Check((byte)Call(c,"GetRawState",i)==states[i],"canonical raw query "+i);
}
void Counts(object c,int a,int b,int d){var v=Field<int[]>(c,"FrustumCounts");Check(v.Length==3&&v[0]==a&&v[1]==b&&v[2]==d,"category counts expected "+a+","+b+","+d+" actual "+string.Join(",",v));}
// Raw outside/uncertain changes remain observable without producing consumer work.
{
    var c=Cache(3);Call(c,"PrimeOutside");Update(c,new byte[]{0,2,3},0,2,1);Counts(c,1,1,0);
    Update(c,new byte[]{2,3,0},0,3,1);Counts(c,1,0,1);
    Update(c,new byte[]{1,1,1},3,3,1);Counts(c,1,1,1);
    Update(c,new byte[]{3,0,2},3,3,1);Counts(c,0,1,1);
    Check(Field<byte[]>(c,"PreviousStates").Take(3).SequenceEqual(new byte[]{1,1,1}),"raw cancellation previous states");
    Update(c,new byte[]{3,0,2},0,0,0);
}
// All owned mappings and raw transitions; previous/current arrays retain canonical raw states.
for(int owned=0;owned<2;owned++)for(byte before=0;before<4;before++)for(byte after=0;after<4;after++)
{
    var c=Cache(1);if(owned!=0)Call(c,"SetOwned",0,true);Call(c,"PrimeOutside");
    Call(c,"Update",Pack(new[]{before}),4);
    int oldAction=before==1||owned!=0&&before==3?1:0,newAction=after==1||owned!=0&&after==3?1:0;
    Update(c,new[]{after},oldAction==newAction?0:1,before==after?0:1,before==after?0:1);
    Counts(c,after==3?0:1,0,0);
    if(oldAction!=newAction){Check(Field<byte[]>(c,"PreviousStates")[0]==before,"previous raw state");Check(Field<byte[]>(c,"CurrentStates")[0]==after,"current raw state");}
}
// Owned raw1<->3 is frustum accounting only; ownership at raw1 does not force a revisit.
{
    var c=Cache(1);Call(c,"SetOwned",0,true);Call(c,"PrimeOutside");Update(c,new byte[]{3},0,0,0);
    Update(c,new byte[]{1},0,1,1);Counts(c,1,0,0);Call(c,"SetOwned",0,false);Update(c,new byte[]{1},0,0,0);
    Call(c,"SetOwned",0,true);Update(c,new byte[]{1},0,0,0);Update(c,new byte[]{3},0,1,1);Counts(c,0,0,0);
    Call(c,"SetOwned",0,false);Update(c,new byte[]{3},1,1,1);Check(Field<byte[]>(c,"PreviousStates")[0]==255,"outside ownership revisit sentinel");
    Call(c,"SetOwned",0,false);Update(c,new byte[]{3},0,0,0);Call(c,"SetOwned",0,true);Update(c,new byte[]{3},1,1,1);
}
// Invalidations remove counted contribution immediately, and same-state packets restore it.
{
    var c=Cache(5);Update(c,new byte[]{0,1,2,3,0},5,5,2);Counts(c,1,2,1);
    Call(c,"Invalidate",0);Counts(c,0,2,1);Update(c,new byte[]{0,1,2,3,0},1,1,1);Counts(c,1,2,1);
    Check(Field<byte[]>(c,"PreviousStates")[0]==255&&Field<int[]>(c,"ChangedIndices")[0]==0,"forced same-state emission");
    Call(c,"Configure",1,(byte)1,true);Update(c,new byte[]{0,1,2,3,0},0,0,0);
    Call(c,"Configure",1,(byte)2,true);Counts(c,1,1,1);Update(c,new byte[]{0,1,2,3,0},1,1,1);Counts(c,1,1,2);
    Call(c,"Configure",1,(byte)2,false);Counts(c,1,1,1);Update(c,new byte[]{0,1,2,3,0},0,0,1);
    Call(c,"Configure",1,(byte)0,true);Call(c,"Invalidate",1);Update(c,new byte[]{0,1,2,3,0},1,1,1);Counts(c,2,1,1);
}
// Empty caches, tail masking, alternate offsets, repeated resets and ignored-state masks.
for(int n=0;n<=17;n++)for(int offset=0;offset<=7;offset+=7)
{
    var c=Cache(n);Call(c,"PrimeOutside");var states=Enumerable.Repeat((byte)3,n).ToArray();Update(c,states,0,0,0,offset);
    var p=Pack(states,offset);if(n%4!=0)p[p.Length-1]^=0xFCFCFCFCu&~((1u<<((n%4)*8))-1u);
    Call(c,"Update",p,offset);Check(Value(c,"ChangedCount")==0&&Value(c,"RawChangedCount")==0,"unused tail lanes ignored");
    for(int i=0;i<n;i++)Call(c,"Invalidate",i);Update(c,states,n,n,(n+3)/4,offset);
    for(int i=0;i<n;i++)Call(c,"SetOcclusionIgnored",i,true);
    Call(c,"Update",Pack(Enumerable.Repeat((byte)1,n).ToArray(),offset),offset);
    for(int i=0;i<n;i++)Check((byte)Call(c,"GetRawState",i)==0,"ignored occlusion canonicalizes raw1");
    Check(Value(c,"ChangedCount")==n,"ignore toggles force every eligible lane");
    Call(c,"Reset");Counts(c,0,0,0);Check((byte)Call(c,"GetRawState",0)==255,"reset uninitialized raw state");
    states=Enumerable.Repeat((byte)1,n).ToArray();Update(c,states,n,n,(n+3)/4,offset);
    Update(c,states,0,0,0,offset);Call(c,"PrimeOutside");Counts(c,0,0,0);
    Check((byte)Call(c,"GetRawState",-1)==255&&(byte)Call(c,"GetRawState",n)==255,"raw query bounds");
}
// Enabling the optimization is opt-in: the old cache still emits every raw transition.
{
    var c=Cache(4,false);Update(c,new byte[]{0,1,2,3},4,4,1);Update(c,new byte[]{2,3,0,1},4,4,1);
    Call(c,"Invalidate",3);Update(c,new byte[]{2,3,0,1},1,1,1);Check(Field<byte[]>(c,"PreviousStates")[0]==255,"pure forced sentinel");
}
// Bounds errors are checked before pointer access, even with zero-count caches.
for(int n=0;n<=5;n++)
{
    var c=Cache(n);foreach(int offset in new[]{-1,9})
    {
        bool caught=false;try{Call(c,"Update",new uint[8],offset);}catch(TargetInvocationException ex){caught=ex.InnerException is ArgumentOutOfRangeException;}Check(caught,"invalid offset rejected");
    }
    if(n!=0){bool caught=false;try{Call(c,"Update",new uint[0],0);}catch(TargetInvocationException ex){caught=ex.InnerException is ArgumentException;}Check(caught,"short packed buffer rejected");}
}
var result="TARGETED_CACHE_CPU_FIXTURE_PASS checks="+checks+" version="+assembly.GetName().Version+"; raw/action mappings, ownership, category counts, forced reuse, tails, reset, prime, masks and bounds; CPU-only.";
System.IO.File.WriteAllText("@@OUT@@/targeted-cache-cpu-fixture.txt",result);return result;
