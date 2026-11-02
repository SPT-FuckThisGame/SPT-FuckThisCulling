// Unity execution bridge METHOD BODY. Build Release first; run only paused Editor Edit mode.
// Exercises real native objects + current AddCandidate/RefreshCoverage/packed consumer, never render/Play/install.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
int checks=0;void Check(bool value,string why){checks++;if(!value)throw new Exception("Audit population fixture: "+why);}
@@FIXTURE_KIT@@
string N(double n)=>n.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
string dll="@@BIN@@/FuckThisCulling.dll";
Check(System.IO.Directory.EnumerateFiles(root+"/src/FuckThisCulling","*.cs",System.IO.SearchOption.AllDirectories).All(p=>System.IO.File.GetLastWriteTimeUtc(p)<=System.IO.File.GetLastWriteTimeUtc(dll)),"build all runtime source before fixture");
var image=Assembly.Load(System.IO.File.ReadAllBytes(dll));var measurement=image.GetType("FuckThisCulling.Diagnostics.RuntimeMeasurement",true);var engineType=image.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var active=KitPluginActive(image)??throw new MissingMemberException("FuckThisCulling.Diagnostics.RuntimeMeasurement","Active");
foreach(var a in AppDomain.CurrentDomain.GetAssemblies()){var reader=KitPluginActive(a);if(reader!=null)Check(reader()==null,"do not disturb another capture");}
string run="@@OUT@@/audit-population-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N");System.IO.Directory.CreateDirectory(run);
var objects=new List<GameObject>();var engines=new List<object>();object capture=null;
bool oldPaused=EditorApplication.isPaused;var oldCulture=System.Threading.Thread.CurrentThread.CurrentCulture;
MeshRenderer Cube(string name,Transform parent=null)
{
    var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name=name;go.transform.position=new Vector3(60000,20000,60000);if(parent!=null)go.transform.SetParent(parent,true);
    var collider=go.GetComponent<Collider>();if(collider!=null)Object.DestroyImmediate(collider);return go.GetComponent<MeshRenderer>();
}
GameObject Node(string name){var go=new GameObject(name);objects.Add(go);go.transform.position=new Vector3(60000,20000,60000);return go;}
Rigidbody Driver(GameObject go){var body=go.AddComponent<Rigidbody>();body.isKinematic=true;body.useGravity=false;return body;}
object Engine(int capacity=32,int budget=128)
{
    // Entries not overridden take their real defaults; this fixture formerly left them null, so pin the ones whose absent-value fallback differs from the shipped default.
    // This census/conservation fixture exercises the explicit fast A/B policy (SlowUnsupportedRecovery=false); ColdRecoveryFixture covers paced recovery.
    var settings=KitSettings(image,("CullLoot",true),("CullMovables",true),("CullWindows",true),("IncludePanes",true),("KeepShadows",false),("CoverJitterCycle",false),("StableQueries",1),("BoundsScale",1.05f),("BoundsPadding",.75f),("HideBudget",256),("MaxExternalStatusChecksPerFrame",32),("MaxUnownedDynamicRefreshesPerFrame",budget),("MaxDynamicAuditMilliseconds",1000f),("SlowUnsupportedRecovery",false),("DisableHiddenLodGroups",false),("OffscreenBehindHides",false),("PreservedShadowMinDiameter",0f),("DecalVisibleSharePercent",0f),("StaticBoundsPadding",-1f));
    var e=KitEngine(image,capacity,settings,KitHost(image,null,"D"),null);engines.Add(e);return e;
}
uint Valid(object e,int index)=>(uint)KitGet(((Array)KitGet(e,"_boxes")).GetValue(index),"valid");
void Tick(object e){KitSet(e,"_coverageFrame",-1);KitCall(e,"RefreshCoverage");Check(!(bool)KitGet(e,"_invalid"),"instrumentation must not fail culling");}
void Packet(object e,int index)
{
    int capacity=((Array)KitGet(e,"_boxes")).Length;var data=new uint[4+(capacity+3)/4];data[4+index/4]=1u<<((index&3)*8);KitSet(e,"_budgetFrame",Time.frameCount);KitSet(e,"_hideAttempts",0);KitSet(e,"_confirmationAdmissions",0);KitConsume(e,data,false);
}
void Start(string name,object e)
{
    Check(capture==null,"one fixture capture");capture=measurement.GetMethod("Start",statics).Invoke(null,new object[]{run+"/"+name+".csv","non-live AuditPopulationFixture; native CPU objects; no render; synthetic budget=128,MaxDynamicAuditMilliseconds=1000(nonbinding fixture only); production config unchanged",null});
    KitCall(capture,"Sample",Time.frameCount,3,e,double.NaN);
}
void Stop(){measurement.GetMethod("Stop",statics).Invoke(null,new object[]{null});capture=null;}
List<Dictionary<string,string>> Csv(string file)
{
    string text=System.IO.File.ReadAllText(file);var rows=new List<string[]>();var row=new List<string>();var field=new System.Text.StringBuilder();bool quoted=false;
    for(int i=0;i<text.Length;i++){char c=text[i];if(c=='"'){if(quoted&&i+1<text.Length&&text[i+1]=='"'){field.Append('"');i++;}else quoted=!quoted;}else if(!quoted&&(c==','||c=='\n')){row.Add(field.ToString().TrimEnd('\r'));field.Clear();if(c=='\n'){rows.Add(row.ToArray());row.Clear();}}else field.Append(c);}
    Check(!quoted,"CSV quotes close");var result=new List<Dictionary<string,string>>();if(rows.Count==0)return result;foreach(var values in rows.Skip(1)){Check(values.Length==rows[0].Length,"CSV column count");result.Add(rows[0].Select((key,index)=>new{key,value=values[index]}).ToDictionary(p=>p.key,p=>p.value));}return result;
}
List<Dictionary<string,string>> Rows(string name)=>Csv(run+"/"+name+".csv.audit-population.csv");
long L(Dictionary<string,string> row,string key)=>long.Parse(row[key],System.Globalization.CultureInfo.InvariantCulture);
try
{
    Check(!Application.isPlaying,"paused Edit mode only");Check(WindowsManager.Instance==null||!WindowsManager.Instance.isActiveAndEnabled,"no active native glass manager; never alter one");EditorApplication.isPaused=true;System.Threading.Thread.CurrentThread.CurrentCulture=new System.Globalization.CultureInfo("fr-FR");
    // Baseline is actual audit list, including unvisited/only-deferred, with exclusive reason plus independent native flags.
    {
        var e=Engine();var steady=Cube("steady,\"quoted\"\nrenderer");Driver(steady.gameObject);steady.gameObject.AddComponent<Animator>();steady.gameObject.AddComponent<Animation>();int si=KitRegister(e,steady);
        var unvisited=Cube("unvisited");Driver(unvisited.gameObject);KitRegister(e,unvisited);var inactive=Cube("inactive");Driver(inactive.gameObject);inactive.gameObject.SetActive(false);KitRegister(e,inactive);
        var onlyDeferred=Cube("only deferred");Driver(onlyDeferred.gameObject);int di=KitRegister(e,onlyDeferred);KitSet(KitEntry(e,di),"coldAuditRemaining",(byte)3);
        Start("population",e);KitSet(KitSettingsOf(e),"MaxUnownedDynamicRefreshesPerFrame._typedValue",1);for(int i=0;i<100;i++){KitSet(e,"_refreshCursor",0);Tick(e);}KitSet(e,"_refreshCursor",3);Tick(e);
        var added=Cube("added after start");Driver(added.gameObject);KitRegister(e,added);Stop();var rows=Rows("population");Check(rows.Count==5,"one row per actual unique subject, not per visit");
        var s=rows.Single(r=>r["rendererPath"].Contains("quoted"));Check(L(s,"visits")==100&&L(s,"initialDriverFlags")==7&&s["initialReason"]=="UnknownDriver"&&L(s,"everPolicyEligible")==0,"many visits one unique driver combination, no recovery");Check(s["rendererPath"].Contains("\"quoted\"\n"),"CSV quoting survives comma quote newline");
        Check(rows.Single(r=>r["rendererPath"]=="unvisited")["neverObservedChange"]=="0","unvisited never classified unchanged");var deferred=rows.Single(r=>r["rendererPath"]=="only deferred");Check(L(deferred,"deferredVisits")==1&&L(deferred,"fullChecks")==0&&deferred["neverObservedChange"]=="0","deferral is not full eligibility observation");
        Check(rows.Single(r=>r["rendererPath"]=="inactive")["initialActive"]=="0","secondary inactive retained behind UnknownDriver");Check(rows.Single(r=>r["cohort"]=="addition")["rendererPath"]=="added after start","addition not baseline");
        var summary=Csv(run+"/population.csv.audit-summary.csv");Check(summary.Where(r=>r["initialReason"]!="__capture__").Sum(r=>L(r,"baselineUnique")+L(r,"addedUnique"))==rows.Count,"deterministic exclusive reason partition");KitRestoreAll(e);
    }
    // Destroy driver -> policy and query recovery -> fresh actual suppression; no duplicate distinct counts.
    {
        var e=Engine();var r=Cube("recovery");var body=Driver(r.gameObject);int index=KitRegister(e,r);Start("recovery",e);for(int n=0;n<9;n++)Tick(e);Object.DestroyImmediate(body);Tick(e);Check(Valid(e,index)==1&&!r.forceRenderingOff,"native driver destruction gains eligibility without hiding");Packet(e,index);Check(r.forceRenderingOff&&KitOwned(e,index),"actual consumer suppresses with fresh proof");for(int n=0;n<5;n++)Tick(e);Stop();var row=Rows("recovery").Single();Check(L(row,"policyRecoveryEvents")==1&&L(row,"queryRecoveryEvents")==1&&L(row,"everPolicyEligible")==1&&L(row,"everQueryValid")==1&&L(row,"everSuppressedAfterRecovery")==1,"recoveries distinct and actual suppression later");Check(row["bodyDriverPath"]=="recovery"&&row["currentBodyDriverPath"]=="destroyed","initial cached identity retained after destruction");KitRestoreAll(e);
    }
    // Reparent to real known WindowBreaker: audit membership is removed before subsequent eligibility gain.
    {
        var e=Engine();var r=Cube("adopted");Driver(r.gameObject);int index=KitRegister(e,r);var owner=Node("known window");owner.SetActive(false);var window=owner.AddComponent<EFT.Interactive.WindowBreaker>();window.Renderer=r;owner.SetActive(true);
        Start("adoption",e);Tick(e);r.transform.SetParent(owner.transform,true);Tick(e);Check((int)KitGet(KitEntry(e,index),"auditIndex")==-1&&Valid(e,index)==1,"real rebind removes audit before gain");Packet(e,index);Check(r.forceRenderingOff,"adopted owner actual suppression");Stop();var row=Rows("adoption").Single();Check(row["removed"]=="1"&&row["everPolicyEligible"]=="1"&&row["everQueryValid"]=="1"&&row["everSuppressedAfterRecovery"]=="1","observation persists after audit exit");KitRestoreAll(e);
    }
    // Policy eligibility != query validity. Boundary snapshots do not turn native disabled into eligible recovery.
    {
        var e=Engine();var disabled=Cube("native disabled");disabled.enabled=false;KitRegister(e,disabled);var forced=Cube("forced off");forced.forceRenderingOff=true;KitRegister(e,forced);
        var noMesh=Cube("no mesh");int ni=KitRegister(e,noMesh);noMesh.GetComponent<MeshFilter>().sharedMesh=null;KitCall(e,"RefreshDynamicEntry",ni);
        Start("query",e);Tick(e);Stop();var rows=Rows("query");Check(rows.All(r=>r["initialReason"]=="Eligible"&&r["everPolicyEligible"]=="0"),"already policy eligible never recovered");Check(rows.Single(r=>r["rendererPath"]=="native disabled")["initialQueryInvalidReason"]=="native-disabled","native disabled reason");Check(rows.Single(r=>r["rendererPath"]=="forced off")["initialQueryInvalidReason"]=="forced-off","forced off reason");Check(rows.Single(r=>r["rendererPath"]=="no mesh")["initialQueryInvalidReason"]=="no-mesh","no mesh reason");Check(rows.All(r=>r["everQueryValid"]=="0"),"no false query recovery");KitRestoreAll(e);
    }
    // Retire/reuse uses a new Entry identity, even when slot and renderer ID are reused.
    {
        var e=Engine();var r=Cube("same renderer reused");Driver(r.gameObject);int index=KitRegister(e,r);Start("reuse",e);Tick(e);KitRetire(e,index);int replacement=KitRegister(e,r);Check(replacement==index,"fixture actually reuses slot");Tick(e);Stop();var rows=Rows("reuse");Check(rows.Count==2&&rows.Select(rw=>rw["uniqueSubjectId"]).Distinct().Count()==2&&rows.Select(rw=>rw["incarnation"]).Distinct().Count()==2,"incarnation identity survives renderer and slot reuse");Check(rows.Single(rw=>rw["retired"]=="1")["everQueryValid"]=="0","replacement cannot recover retired subject");KitRestoreAll(e);
    }
    // End-only driver destruction is labeled boundary-only, not an audit/runtime recovery.
    {
        var e=Engine();var r=Cube("boundary only");var driver=Driver(r.gameObject);KitRegister(e,r);Start("boundary",e);Object.DestroyImmediate(driver);Stop();var row=Rows("boundary").Single();Check(row["boundaryPolicyRecoveryEvents"]=="1"&&row["policyRecoveryEvents"]=="0"&&row["everPolicyEligible"]=="0","end census cannot retroactively credit audit");KitRestoreAll(e);
    }
    {
        var e=Engine();var r=Cube("boundary flags behind driver");Driver(r.gameObject);KitRegister(e,r);Start("boundary-flags",e);Tick(e);r.enabled=false;r.forceRenderingOff=true;r.gameObject.SetActive(false);Stop();var row=Rows("boundary-flags").Single();Check(row["currentReason"]=="UnknownDriver"&&row["initialActive"]=="1"&&row["currentActive"]=="0"&&row["currentEnabled"]=="0"&&row["currentForceRenderingOff"]=="1"&&row["boundaryStateChanges"]=="1"&&row["neverObservedChange"]=="0","secondary boundary changes cannot be misclassified unchanged behind primary driver reason");KitRestoreAll(e);
    }
    {
        var e=Engine();var r=Cube("destroyed audit renderer");Driver(r.gameObject);KitRegister(e,r);Start("destroyed",e);Tick(e);Object.DestroyImmediate(r.gameObject);Tick(e);Stop();var row=Rows("destroyed").Single();Check(row["retired"]=="1"&&row["removed"]=="1"&&row["exitStatus"]=="retired"&&row["neverObservedChange"]=="0","actual native destruction retires/censors subject");KitRestoreAll(e);
    }
    // InspectOwner deliberately retires the old Entry; replacement known-owner entries are not phantom audit subjects.
    {
        var e=Engine();var r=Cube("inspected adoption");Driver(r.gameObject);KitRegister(e,r);var owner=Node("inspected native window");owner.SetActive(false);var window=owner.AddComponent<EFT.Interactive.WindowBreaker>();window.Renderer=r;owner.SetActive(true);
        Start("inspected-owner",e);Tick(e);r.transform.SetParent(owner.transform,true);KitCall(e,"InspectOwner",window);Stop();var row=Rows("inspected-owner").Single();Check(row["retired"]=="1"&&row["everPolicyEligible"]=="0"&&row["everQueryValid"]=="0","new recognized-owner incarnation cannot recover retired audit subject");KitRestoreAll(e);
    }
    // Engine cutover / null mode / reenter and separate captures retain no mixed epochs or study references.
    {
        var first=Engine();var r=Cube("epoch subject");Driver(r.gameObject);KitRegister(first,r);var second=Engine();KitRegister(second,r);Start("epochs",first);Tick(first);KitCall(capture,"Sample",Time.frameCount,0,null,double.NaN);KitCall(capture,"Sample",Time.frameCount,3,second,double.NaN);Tick(second);Stop();var rows=Rows("epochs");Check(rows.Count==2&&rows.Select(rw=>rw["engineEpoch"]).Distinct().Count()==2,"engine epoch cutover distinct");Check(KitGet(first,"_auditStudy")==null&&KitGet(second,"_auditStudy")==null,"stop releases engine-owned study refs");Start("next-capture",second);Stop();Check(Rows("next-capture").Count==1,"new capture does not retain old subjects");KitRestoreAll(first);KitRestoreAll(second);
        Check(rows.Single(row=>row["exitStatus"]=="engine-cutover")["neverObservedChange"]=="0"&&rows.Single(row=>row["exitStatus"]=="capture-stop")["neverObservedChange"]=="1","premature engine cutover is censored, completed unchanged exposure is separate");
    }
    // Empty isolated engine and no-engine capture still export explicit status without false census.
    {var e=Engine();Start("empty",e);Stop();Check(Rows("empty").Count==0&&Csv(run+"/empty.csv.audit-summary.csv").Single()["initialReason"]=="__capture__","empty census has metadata status");}
    {Start("no-engine",null);Stop();var row=Csv(run+"/no-engine.csv.audit-summary.csv").Single();Check(row["engineEpoch"]=="0"&&row["exitStatus"]=="no-engine","no active engine is explicit, not population zero");}
    {
        var e=Engine();var r=Cube("disposed subject");Driver(r.gameObject);KitRegister(e,r);Start("disposed",e);Tick(e);KitDispose(e);Check(KitGet(e,"_auditStudy")==null&&KitGet(capture,"_auditEngine")==null,"real Dispose clears both study-owned engine references");Stop();Check(Rows("disposed").Single()["exitStatus"]=="engine-disposed","real Dispose censors observation");
        Check(Rows("disposed").Single()["neverObservedChange"]=="0","premature engine disposal cannot be unchanged evidence");
    }
    // A one-off boundary failure is incomplete evidence, never a culling failure or a silently valid zero census.
    {
        var e=Engine();var r=Cube("snapshot failure");Driver(r.gameObject);KitRegister(e,r);Start("incomplete",e);var population=(List<int>)KitGet(e,"_coverageAuditEntries");population.Add(int.MaxValue);Stop();population.RemoveAt(population.Count-1);Check(!(bool)KitGet(e,"_invalid"),"study failure does not call culling Fail");var summary=Csv(run+"/incomplete.csv.audit-summary.csv");Check(summary.All(row=>row["studyStatus"]=="incomplete"&&row["studyError"].Length>0),"boundary errors explicitly invalidate evidence");KitRestoreAll(e);
    }
    // Same current method, same native objects, same real visit sequence; timed batches exclude capture boundary costs.
    {
        var rs=new List<MeshRenderer>();for(int n=0;n<128;n++){var r=Cube("timing "+n);Driver(r.gameObject);rs.Add(r);}
        var method=engineType.GetMethod("RefreshCoverage",flags);var p=System.Linq.Expressions.Expression.Parameter(typeof(object),"engine");var refresh=System.Linq.Expressions.Expression.Lambda<Action<object>>(System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Convert(p,engineType),method),p).Compile();
        var timings=new System.Text.StringBuilder("round,arm,calls,visits,elapsedMs\n");var states=new List<string>();
        for(int round=0;round<6;round++)for(int order=0;order<2;order++)
        {
            bool on=(round+order)%2==1;var e=Engine(128);foreach(var r in rs)KitRegister(e,r);for(int n=0;n<8;n++){KitSet(e,"_coverageFrame",-1);refresh(e);}if(on)Start("timing-"+round,e);
            long ticks=0;for(int n=0;n<32;n++){KitSet(e,"_coverageFrame",-1);long before=System.Diagnostics.Stopwatch.GetTimestamp();refresh(e);ticks+=System.Diagnostics.Stopwatch.GetTimestamp()-before;Check(KitStat(e,"CoverageAuditChecks")==128&&!(bool)KitGet(e,"_invalid"),"same full native visit sequence and nonbinding ceiling in every timed arm");}
            string state=string.Join(";",Enumerable.Range(0,128).Select(n=>Valid(e,n)+":"+KitVersion(e,n)+":"+KitGet(KitEntry(e,n),"coldAuditRemaining")+":"+rs[n].enabled+":"+rs[n].forceRenderingOff+":"+rs[n].shadowCastingMode));states.Add(state);Check(states.All(s=>s==state),"capture ON/OFF preserves actual native state + visit outcomes");
            if(on){Stop();Check(Rows("timing-"+round).Sum(rw=>L(rw,"visits"))==4096,"capture visits match same actual current method");}
            timings.AppendLine(string.Join(",",round,on?"capture-on":"capture-off",32,4096,N(ticks*1000.0/System.Diagnostics.Stopwatch.Frequency)));KitRestoreAll(e);
        }
        System.IO.File.WriteAllText(run+"/overhead.csv",timings.ToString());
    }
    string result="AUDIT_POPULATION_PASS checks="+checks+"; artifacts="+run+"; classification=non-live synthetic native CPU fixture; overhead.csv reports measured capture-on/off costs, not zero overhead or live gameplay population";System.IO.File.WriteAllText(run+"/result.txt",result);return result;
}
catch(Exception ex){System.IO.File.WriteAllText(run+"/failure.txt",ex.ToString());throw;}
finally
{
    try{if(capture!=null&&ReferenceEquals(active(),capture))Stop();}
    finally{try{foreach(var e in engines)try{KitRestoreAll(e);}catch{}}finally{foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);System.Threading.Thread.CurrentThread.CurrentCulture=oldCulture;EditorApplication.isPaused=oldPaused;}}
}
