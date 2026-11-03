// Editor bridge method body; exercises built gate snapshot/reconcile/restore cursors only.
// Owns its static-content-list substitution; no native Update, jobs, frames or GPU work.
if(EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("LOD ownership fixture requires already-paused Edit mode.");
@@FIXTURE_KIT@@
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var gt=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);
var layout=Activator.CreateInstance(assembly.GetType("FuckThisCulling.PerfectCulling.PcLayout",true),true);
object Get(object o,string n)=>o.GetType().GetField(n,flags).GetValue(o);
void Set(object o,string n,object v)=>o.GetType().GetField(n,flags).SetValue(o,v);
object Call(object o,string n,params object[] args)
{
    var method=o.GetType().GetMethods(flags).Single(m=>m.Name==n&&m.GetParameters().Length==args.Length);
    try{return method.Invoke(o,args);}catch(TargetInvocationException e){throw new Exception("LOD fixture call "+n,e.InnerException??e);}
}
void Drain(object work){var cursor=(System.Collections.IEnumerator)work;try{while(cursor.MoveNext()){} }finally{(cursor as IDisposable)?.Dispose();}}
var native=((FieldInfo)Get(layout,"DynamicJob")).DeclaringType.Assembly;
var gridType=((FieldInfo)Get(layout,"DynamicJob")).DeclaringType;
var contentField=gridType.GetField("list_0",statics);var originalContent=contentField.GetValue(null);
var cellType=native.GetType("Koenigz.PerfectCulling.EFT.AutocullLODGroupCell",true);
var samplerType=((FieldInfo)Get(layout,"RecomputeJob")).DeclaringType;
var switcherType=((FieldInfo)Get(layout,"SwitcherRenderers")).DeclaringType;
var worker=samplerType.GetField("disableWorkThread",statics);var allow=switcherType.GetProperty("AllowRuntimeUpdate",statics);
bool originalWorker=(bool)worker.GetValue(null),originalAllow=(bool)allow.GetValue(null,null);
var objects=new List<GameObject>();var gates=new List<object>();
int checks=0;void Check(bool value,string why){checks++;if(!value)throw new Exception("LOD ownership fixture: "+why);}
LODGroup Group(string name,bool enabled)
{
    var go=new GameObject("HiZ LOD ownership fixture "+name);go.SetActive(false);objects.Add(go);
    var group=go.AddComponent<LODGroup>();group.enabled=enabled;return group;
}
object Cell(params LODGroup[] groups)
{
    // Construct empty, then inject membership so the native bounds helper is not part of this test.
    var cell=Activator.CreateInstance(cellType,new object[]{new List<LODGroup>()});
    Set(cell,"_lodGroups",groups==null?null:new List<LODGroup>(groups));return cell;
}
void Content(params object[] cells)
{
    var list=(System.Collections.IList)Activator.CreateInstance(contentField.FieldType);
    foreach(var cell in cells)list.Add(cell);contentField.SetValue(null,list);
}
object Gate()
{
    var gate=Activator.CreateInstance(gt,true);gates.Add(gate);
    var saved=Activator.CreateInstance(gt.GetNestedType("Snapshot",BindingFlags.NonPublic),true);
    Set(saved,"_workerDisabled",originalWorker);Set(saved,"_switchersAllowed",originalAllow);
    Set(gate,"_snapshot",saved);return gate;
}
string Status(object gate)=>(string)gt.GetProperty("Status",flags).GetValue(gate,null);
try
{
    var disabled=Group("disabled",false);var enabled=Group("originally enabled",true);
    var external=Group("external disable",false);var destroyed=Group("destroyed after write",false);
    Content(Cell(disabled,enabled,external,destroyed),Cell(disabled),Cell((LODGroup[])null),null);
    var gate=Gate();Drain(Call(gate,"SnapshotSteps"));
    Check(!disabled.enabled&&enabled.enabled&&!external.enabled,"snapshot captures without writing");
    Check(((System.Collections.IDictionary)KitGet(gate,"LodGroups._lodGroupOriginals")).Count==4,"shared cell groups are deduplicated and null entries/lists ignored");
    Drain(Call(gate,"ReconcileSteps",true));
    Check(disabled.enabled&&enabled.enabled&&external.enabled&&destroyed.enabled,"D handoff enables disabled groups and retains original enables");
    Check(Status(gate).Contains("lodGroups owned 3, restored 0, relinquished 0"),"only original disables are owned");
    external.enabled=false;enabled.enabled=false;
    Drain(Call(gate,"ReconcileSteps",true));
    Check(!external.enabled&&!enabled.enabled,"repeat reconciliation never steals external disables");
    Object.DestroyImmediate(destroyed.gameObject);
    Call(gate,"Restore");
    Check(!disabled.enabled,"Restore returns owned group to exact disabled baseline");
    Check(!external.enabled&&!enabled.enabled,"external changes are relinquished, including unowned originally enabled group");
    Check(Status(gate).Contains("lodGroups owned 0, restored 1, relinquished 1, destroyed 1"),"restoration reports restored, relinquished and destroyed writes");
    Call(gate,"Restore");Check(!disabled.enabled&&!external.enabled&&!enabled.enabled,"duplicate restore is inert");
    enabled.enabled=true;Content(Cell(enabled));var untouched=Gate();Drain(Call(untouched,"SnapshotSteps"));Drain(Call(untouched,"ReconcileSteps",false));Call(untouched,"Restore");
    Check(enabled.enabled&&Status(untouched).Contains("lodGroups owned 0, restored 0, relinquished 0"),"original enable is untouched through non-seeded handoff and Restore");
    Content(Cell(disabled));var cancelled=Gate();Drain(Call(cancelled,"SnapshotSteps"));
    var partial=(System.Collections.IEnumerator)Call(cancelled,"ReconcileSteps",true);
    try{Check(partial.MoveNext()&&disabled.enabled,"sliced handoff journals the write before yielding");}
    finally{(partial as IDisposable)?.Dispose();Call(cancelled,"Restore");}
    Check(!disabled.enabled,"cancelled partial reconciliation restores its recorded write");
    var snapshotCancelled=Gate();var partialSnapshot=(System.Collections.IEnumerator)Call(snapshotCancelled,"SnapshotSteps");
    try{Check(partialSnapshot.MoveNext()&&!disabled.enabled,"partial snapshot is write-free");}
    finally{(partialSnapshot as IDisposable)?.Dispose();Call(snapshotCancelled,"Restore");}
    Check(!disabled.enabled,"cancelled snapshot never acquires LOD writes");
    contentField.SetValue(null,null);var empty=Gate();Drain(Call(empty,"SnapshotSteps"));Drain(Call(empty,"ReconcileSteps",true));Call(empty,"Restore");
    Check(Status(empty).Contains("lodGroups owned 0, restored 0, relinquished 0"),"null native static-content list is empty");
    return "PC_LOD_GROUP_OWNERSHIP_PASS checks="+checks+"; built snapshot/reconcile/Restore cursors, dedupe/null membership, original enables untouched, external disable relinquished, destroyed owner counted, duplicate and partial-cancellation restore. No native Update, gameplay rendering, Unity LOD-selection pixels or performance exercised.";
}
finally
{
    try{foreach(var gate in gates)Call(gate,"Restore");}
    finally
    {
        contentField.SetValue(null,originalContent);worker.SetValue(null,originalWorker);allow.SetValue(null,originalAllow,null);
        foreach(var go in objects)if(go!=null)Object.DestroyImmediate(go);
    }
}
