// CPU-only numeric checks against the actual built runtime class. No cameras, renderers or GPU work.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var type=assembly.GetType("FuckThisCulling.VisibilityDeltaCache",true);
var update=type.GetMethod("Update",flags);var setIgnored=type.GetMethod("SetOcclusionIgnored",flags);var reset=type.GetMethod("Reset",flags);var invalidate=type.GetMethod("Invalidate",flags);
if(setIgnored==null)throw new Exception("Build the new cache primitive before running this fixture.");
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Visibility stability cache fixture: "+why);}
object Cache(int n)=>Activator.CreateInstance(type,flags,null,new object[]{n},null);
int Value(object cache,string name)=>(int)type.GetProperty(name,flags).GetValue(cache);
void Ignore(object cache,int index,bool ignored)=>setIgnored.Invoke(cache,new object[]{index,ignored});
void Invalid(object cache,int index)=>invalidate.Invoke(cache,new object[]{index});
byte Canonical(int raw,bool ignored)=>(byte)(ignored&&raw<2?0:raw);
uint[] Pack(byte[] states,int offset,int salt)
{
    var packed=new uint[offset+(states.Length+3)/4];for(int i=0;i<packed.Length;i++)packed[i]=unchecked(0xF4FCF8FCu+(uint)(salt*4));
    for(int i=0;i<states.Length;i++){int shift=(i&3)*8;uint reason=(uint)((i*11+salt)&63);packed[offset+i/4]=(packed[offset+i/4]&~(255u<<shift))|((reason<<2|states[i])<<shift);}return packed;
}
void Observe(object cache,uint[] packed,int offset,byte[] expected,byte[] previous,bool first,HashSet<int> forced=null)
{
    var original=(uint[])packed.Clone();update.Invoke(cache,new object[]{packed,offset});
    Check(original.SequenceEqual(packed),"source packed input is immutable");
    var indices=(int[])type.GetField("ChangedIndices",flags).GetValue(cache);var old=(byte[])type.GetField("PreviousStates",flags).GetValue(cache);var current=(byte[])type.GetField("CurrentStates",flags).GetValue(cache);
    int changes=0;var words=new HashSet<int>();
    for(int i=0;i<expected.Length;i++)if(first||expected[i]!=previous[i]||forced!=null&&forced.Contains(i))
    {
        Check(indices[changes]==i,"ordered changed index "+i);Check(current[changes]==expected[i],"current canonical state "+i);
        Check(old[changes]==(first||forced!=null&&forced.Contains(i)?255:previous[i]),"previous state/sentinel "+i);changes++;words.Add(i/4);
    }
    Check(Value(cache,"ChangedCount")==changes,"exact changed count");Check(Value(cache,"ExaminedWords")==words.Count,"exact examined-word count");
    Array.Copy(expected,previous,expected.Length);
}
// All16 masks and all256 combinations of four raw states, with varying reason bits.
for(int mask=0;mask<16;mask++)
{
    var cache=Cache(4);var previous=new byte[4];for(int lane=0;lane<4;lane++)Ignore(cache,lane,(mask&(1<<lane))!=0);
    for(int raw=0;raw<256;raw++)
    {
        var states=new byte[4];var expected=new byte[4];for(int lane=0;lane<4;lane++){states[lane]=(byte)((raw>>(lane*2))&3);expected[lane]=Canonical(states[lane],(mask&(1<<lane))!=0);}
        Observe(cache,Pack(states,4,raw+mask),4,expected,previous,raw==0);
    }
}
// Multiword/tail counts, every lane, empty caches, alternative offsets and invalid indices.
for(int n=0;n<=9;n++)for(int pattern=0;pattern<3;pattern++)
{
    var cache=Cache(n);var previous=new byte[n];var ignored=new bool[n];int offset=pattern==0?0:pattern==1?4:7;
    foreach(int invalidIndex in new[]{int.MinValue,-1,n,int.MaxValue}){Ignore(cache,invalidIndex,true);Ignore(cache,invalidIndex,false);Invalid(cache,invalidIndex);}
    for(int i=0;i<n;i++){ignored[i]=pattern==0||pattern==1&&(i&1)==0;Ignore(cache,i,ignored[i]);}
    for(int raw=0;raw<12;raw++)
    {
        var states=new byte[n];var expected=new byte[n];for(int i=0;i<n;i++){states[i]=(byte)((raw+i)%4);expected[i]=Canonical(states[i],ignored[i]);}
        Observe(cache,Pack(states,offset,raw*7),offset,expected,previous,raw==0);
    }
}
// Toggling forces one lane even when its effective state is already visible; duplicate calls do not.
for(int raw=0;raw<4;raw++)for(int lane=0;lane<7;lane++)
{
    var cache=Cache(7);var previous=new byte[7];var states=Enumerable.Repeat((byte)raw,7).ToArray();var expected=(byte[])states.Clone();
    Observe(cache,Pack(states,4,0),4,expected,previous,true);
    Ignore(cache,lane,true);expected[lane]=Canonical(raw,true);Observe(cache,Pack(states,4,1),4,expected,previous,false,new HashSet<int>{lane});
    Ignore(cache,lane,true);Observe(cache,Pack(states,4,17),4,expected,previous,false);
    Invalid(cache,lane);Observe(cache,Pack(states,4,18),4,expected,previous,false,new HashSet<int>{lane});
    Ignore(cache,lane,false);expected[lane]=(byte)raw;Observe(cache,Pack(states,4,19),4,expected,previous,false,new HashSet<int>{lane});
    Ignore(cache,lane,false);Observe(cache,Pack(states,4,20),4,expected,previous,false);
    Ignore(cache,lane,true);Ignore(cache,lane,false);Observe(cache,Pack(states,4,21),4,expected,previous,false,new HashSet<int>{lane});
}
// Guards must remain 2/3 while ignored; transitions into them still reach the consumer immediately.
{
    var cache=Cache(5);var previous=new byte[5];bool first=true;for(int i=0;i<5;i++)Ignore(cache,i,true);
    foreach(byte raw in new byte[]{1,0,2,3,1,3,2,0}){var states=Enumerable.Repeat(raw,5).ToArray();var expected=Enumerable.Repeat(Canonical(raw,true),5).ToArray();Observe(cache,Pack(states,4,raw),4,expected,previous,first);first=false;}
}
// Reset clears ignore masks and publishes a complete fresh uncanonicalized result.
{
    var cache=Cache(5);var previous=new byte[5];var states=Enumerable.Repeat((byte)1,5).ToArray();for(int i=0;i<5;i++)Ignore(cache,i,true);
    Observe(cache,Pack(states,4,0),4,new byte[5],previous,true);reset.Invoke(cache,null);Check(Value(cache,"ChangedCount")==0&&Value(cache,"ExaminedWords")==0,"reset counters");
    Observe(cache,Pack(states,4,1),4,states,previous,true);Observe(cache,Pack(states,4,2),4,states,previous,false);
    var tail=Pack(states,4,3);tail[5]^=0xFCFCFC00u;Observe(cache,tail,4,states,previous,false);
}
var result="VISIBILITY_STABILITY_CACHE_FIXTURE_PASS checks="+checks+" version="+assembly.GetName().Version+"; exhaustive masks/states, guards, tails, reasons, immutable input, toggles/idempotence/invalidation/reset; CPU-only.";
System.IO.File.WriteAllText("@@OUT@@/visibility-stability-cache-fixture.txt",result);return result;
