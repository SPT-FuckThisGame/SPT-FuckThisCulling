// Matched exact consumers; synthetic packed visibility, no rendering or native writes.
EditorApplication.isPaused=true;
const string root="@@OUT@@";
const BindingFlags f=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
object Empty(Type t)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
void Set(object o,string n,object v)=>o.GetType().GetField(n,f).SetValue(o,v);
object Get(object o,string n)=>o.GetType().GetField(n,f).GetValue(o);
var generic=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(a=>a!=null);
object Config<T>(T value){var c=Empty(generic.MakeGenericType(typeof(T)));Set(c,"_typedValue",value);return c;}
var rows=new List<string>{"version,scenario,candidates,samples,decodeMeanMs,decodeP95Ms,scanMeanMs,classificationMeanMs,confirmationMeanMs,rawChangesMean,actionChangesMean,frustumMesh,frustumTree,frustumPane,nativeStateWrites"};
foreach(string version in new[]{"GPU-mask"})
{
    var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
    var et=a.GetType("FuckThisCulling.Engine.VisibilityEngine",true);var ht=a.GetType("FuckThisCulling.Plugin",true);var entry=et.GetNestedType("Entry",BindingFlags.NonPublic);var box=et.GetNestedType("Box",BindingFlags.NonPublic);var slotType=et.GetNestedType("Slot",BindingFlags.NonPublic);
    var host=Empty(ht);Set(host,"KeepShadows",Config(true));Set(host,"StableQueries",Config(18));Set(host,"CoverJitterCycle",Config(false));Set(host,"HideBudget",Config(256));Set(host,"MaxExternalStatusChecksPerFrame",Config(0));
    var engine=Empty(et);Set(engine,"_host",host);Set(engine,"_pendingHead",-1);Set(engine,"_pendingTail",-1);Set(engine,"_budgetFrame",-1);Set(engine,"_generation",1);Set(engine,"_admissionToken",-1);
    const int n=405037,changed=90000;var entries=(System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entry));entries.GetType().GetProperty("Capacity").SetValue(entries,n);
    var boxes=Array.CreateInstance(box,n);var valid=Activator.CreateInstance(box);Set(valid,"valid",1u);var owned=new List<int>(n);var suppressed=new int[3];
    for(int i=0;i<n;i++){var e=Activator.CreateInstance(entry,true);Set(e,"owned",true);Set(e,"ownedIndex",i);Set(e,"kind",(byte)(i%3));entries.Add(e);boxes.SetValue(valid,i);owned.Add(i);suppressed[i%3]++;}Set(engine,"_entries",entries);Set(engine,"_boxes",boxes);Set(engine,"_owned",owned);
    foreach(string name in new[]{"_desired","_retry","_waiting"})Set(engine,name,new List<int>(n));
    foreach(string name in new[]{"InFrustum","AlreadyDisabled"})Set(engine,name,new int[3]);Set(engine,"Suppressed",suppressed);Set(engine,"_applyQueue",new int[n]);
    Set(engine,"_deltaCache",Activator.CreateInstance(a.GetType("FuckThisCulling.Engine.VisibilityDeltaCache"),f,null,new object[]{n},null));
    var slot=Activator.CreateInstance(slotType,true);Set(slot,"queryProjection",Matrix4x4.identity);Set(engine,"_retained",slot);
    int compact=4+(n+3)/4,masks=(compact-4+31)/32;bool gpu=true;Set(engine,"_compactWords",compact);Set(engine,"_dirtyMaskWords",masks);Set(engine,"_words",compact+1+masks);Set(engine,"_lastDecodedToken",-1);var data=new uint[compact+1+masks];for(int i=4;i<compact;i++)data[i]=0x01010101u;
    var consume=et.GetMethod("ConsumeData",f);var args=new object[]{data,false};int token=0;
    double Read(string name){var field=et.GetField(name,f);return field==null?double.NaN:Convert.ToDouble(field.GetValue(engine));}
    foreach(string scenario in new[]{"unchanged-owned","owned-frustum-90k"})
    {
        var samples=new List<double>();double scans=0,classes=0,confirms=0,raw=0,actions=0;
        for(int i=0;i<96;i++)
        {
            uint packed=scenario=="unchanged-owned"||i%2==0?0x01010101u:0x03030303u;for(int w=4;w<4+changed/4;w++)data[w]=packed;
            if(gpu){data[compact]=(uint)token;for(int m=0;m<masks;m++){int left=changed/4-m*32;data[compact+1+m]=scenario=="unchanged-owned"?0u:left>=32?uint.MaxValue:left<=0?0u:(1u<<left)-1;}}
            Set(slot,"token",++token);Set(engine,"_budgetFrame",-1);consume.Invoke(engine,args);
            if(i>=32){samples.Add(Read("DecodeMs"));scans+=Read("PackedScanMs");classes+=Read("ClassificationMs");confirms+=Read("ConfirmationMs");raw+=Read("ChangedRenderers");actions+=Read("ActionableRenderers");}
        }
        if((long)Get(engine,"StateWrites")!=0||owned.Count!=n)throw new Exception("Probe changed native/held visibility");
        var frustum=(int[])Get(engine,"InFrustum");int expected=scenario=="unchanged-owned"?n:n-changed;
        if(frustum.Sum()!=expected)throw new Exception("Frustum aggregation mismatch "+version+" "+scenario);
        samples.Sort();string N(double v)=>v.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
        rows.Add(string.Join(",",version,scenario,n,samples.Count,N(samples.Average()),N(samples[(int)((samples.Count-1)*.95)]),N(scans/samples.Count),N(classes/samples.Count),N(confirms/samples.Count),N(raw/samples.Count),N(actions/samples.Count),frustum[0],frustum[1],frustum[2],Get(engine,"StateWrites")));
    }
}
System.IO.File.WriteAllLines(root+"/gpu-option-cpu-probe.csv",rows);return string.Join("\n",rows)+"\nExact built CPU consumers, synthetic405037 held candidates, matched frustum counts and zero native writes. No live/GPU/frame performance claim.";
