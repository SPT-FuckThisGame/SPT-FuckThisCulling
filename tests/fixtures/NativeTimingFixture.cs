// Validates the freshly built portable native DLL through real render-thread events.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var type=assembly.GetType("FuckThisCulling.Engine.GpuTiming",true);
var rt=new RenderTexture(32,32,0,RenderTextureFormat.RFloat){enableRandomWrite=true};rt.Create();
object timing=null;var packet=System.Runtime.InteropServices.Marshal.AllocHGlobal(8);
var fence=new ComputeBuffer(1,4);fence.SetData(new uint[]{1});var commands=new UnityEngine.Rendering.CommandBuffer{name="FuckThisCulling native timing fixture"};
try
{
    timing=Activator.CreateInstance(type,flags,null,new object[]{"@@BIN@@",rt},null);
    var callback=(IntPtr)type.GetProperty("Callback",flags).GetValue(timing);
    System.Runtime.InteropServices.Marshal.WriteInt32(packet,1);
    commands.IssuePluginEventAndData(callback,0,packet);commands.SetRenderTarget(rt);commands.ClearRenderTarget(false,true,Color.black);
    commands.IssuePluginEventAndData(callback,1,packet);commands.ClearRenderTarget(false,true,Color.white);commands.IssuePluginEventAndData(callback,2,packet);
    int errors=0,callbacks=0;Action<UnityEngine.Rendering.AsyncGPUReadbackRequest> read=r=>{callbacks++;if(r.hasError)errors++;};
    commands.RequestAsyncReadback(fence,read);Graphics.ExecuteCommandBuffer(commands);UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();
    commands.Clear();commands.IssuePluginEventAndData(callback,3,IntPtr.Zero);commands.RequestAsyncReadback(fence,read);Graphics.ExecuteCommandBuffer(commands);UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();
    type.GetMethod("Drain",flags).Invoke(timing,null);
    int count=(int)type.GetProperty("Samples",flags).GetValue(timing),invalid=(int)type.GetProperty("Invalid",flags).GetValue(timing),drops=(int)type.GetProperty("Drops",flags).GetValue(timing);
    if(callbacks!=2||errors!=0||count!=1||invalid!=0||drops!=0)throw new Exception($"Native fixture failed callbacks={callbacks},errors={errors},samples={count},invalid={invalid},drops={drops}");
    var result="NATIVE_TIMING_FIXTURE_PASS samples=1 invalid=0 drops=0; x64 packet/record ABI, relative DLL resolution, render-thread events, compact fences and shutdown. Fixture timings are not client performance.";
    System.IO.File.WriteAllText("@@OUT@@/native-timing-fixture.txt",result);return result;
}
finally{commands.Release();((IDisposable)timing)?.Dispose();fence.Release();System.Runtime.InteropServices.Marshal.FreeHGlobal(packet);rt.Release();Object.DestroyImmediate(rt);}
