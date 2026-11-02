// Pure CPU construction checks through the runtime helper; no renderers or GPU resources.
EditorApplication.isPaused=true;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var engine=assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
var axesType=engine.GetNestedType("BoxAxes",BindingFlags.NonPublic);
var helper=engine.GetMethod("TryOrientedAxes",flags);
int checks=0;
void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Oriented bounds CPU fixture: "+why);}
bool Near(Vector3 actual,Vector3 expected,float tolerance=.0002f)=>(actual-expected).sqrMagnitude<=tolerance*tolerance;
Vector4 Field(object axes,string name)=>(Vector4)axesType.GetField(name,flags).GetValue(axes);
Vector3 Center(object axes){var x=Field(axes,"x");var y=Field(axes,"y");var z=Field(axes,"z");return new Vector3(x.w,y.w,z.w);}
Vector3 Axis(object axes,string name){var v=Field(axes,name);return new Vector3(v.x,v.y,v.z);}
bool Construct(Bounds local,Matrix4x4 matrix,Bounds raw,float scale,float padding,bool enabled,bool batched,out object axes)
{
    object[] args={local,matrix,raw,scale,padding,enabled,batched,null};
    bool result=(bool)helper.Invoke(null,args);axes=args[7];return result;
}
Bounds Envelope(Bounds local,Matrix4x4 matrix)
{
    var result=new Bounds(matrix.MultiplyPoint3x4(local.center),Vector3.zero);
    for(int i=0;i<8;i++)result.Encapsulate(matrix.MultiplyPoint3x4(local.center+Vector3.Scale(local.extents,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1))));
    return result;
}
void Fallback(Bounds local,Matrix4x4 matrix,Bounds raw,float scale,float padding,bool enabled,bool batched,string reason)
{
    object axes;Check(!Construct(local,matrix,raw,scale,padding,enabled,batched,out axes),reason+" rejects orientation");
    var extent=raw.extents*scale+Vector3.one*padding;
    Check(Near(Center(axes),raw.center),reason+" keeps fallback world center");
    Check(Near(Axis(axes,"x"),new Vector3(extent.x,0,0))&&Near(Axis(axes,"y"),new Vector3(0,extent.y,0))&&Near(Axis(axes,"z"),new Vector3(0,0,extent.z)),reason+" outputs complete padded AABB axes");
}
Check(helper!=null&&axesType!=null,"runtime helper and layout exist");
Check(System.Runtime.InteropServices.Marshal.SizeOf(axesType)==48,"axis entry has three float4s / 48-byte stride");
var localBounds=new Bounds(new Vector3(2,-1,3),new Vector3(8,2,1));
var rotation=Quaternion.Euler(19,37,-13);
var matrix=Matrix4x4.TRS(new Vector3(47,-12,81),rotation,new Vector3(2,3,.5f));
var rawBounds=Envelope(localBounds,matrix);
const float scale=1.05f,padding=.75f;
object oriented;
Check(Construct(localBounds,matrix,rawBounds,scale,padding,true,false,out oriented),"rotated nonuniform scaled mesh is oriented");
Check(Near(Center(oriented),matrix.MultiplyPoint3x4(localBounds.center)),"nonzero local center is transformed and packed in w");
var originalAxes=new[]{matrix.MultiplyVector(new Vector3(localBounds.extents.x*scale,0,0)),matrix.MultiplyVector(new Vector3(0,localBounds.extents.y*scale,0)),matrix.MultiplyVector(new Vector3(0,0,localBounds.extents.z*scale))};
var names=new[]{"x","y","z"};
for(int i=0;i<3;i++)
{
    var axis=Axis(oriented,names[i]);
    Check(Near(axis,originalAxes[i]+originalAxes[i].normalized*padding),"axis "+names[i]+" gets FULL world padding after scaled-envelope check");
    Check(Mathf.Abs(axis.magnitude-originalAxes[i].magnitude-padding)<.0002f,"axis "+names[i]+" padding length");
}
// Every face is displaced by the full padding, containing the unpadded box plus a padding ball.
for(int corner=0;corner<8;corner++)
{
    var point=Center(oriented);
    for(int axis=0;axis<3;axis++)point+=originalAxes[axis]*((corner&(1<<axis))==0?-1:1);
    for(int face=0;face<3;face++)
    {
        var ballPoint=point+originalAxes[face].normalized*padding;
        for(int axis=0;axis<3;axis++)Check(Mathf.Abs(Vector3.Dot(ballPoint-Center(oriented),originalAxes[axis].normalized))<=Axis(oriented,names[axis]).magnitude+.0002f,"mesh corner plus padding ball stays inside padded OBB");
    }
}
var paddedEnvelope=Vector3.zero;
foreach(var name in names){var axis=Axis(oriented,name);paddedEnvelope+=new Vector3(Mathf.Abs(axis.x),Mathf.Abs(axis.y),Mathf.Abs(axis.z));}
var aabbExtent=rawBounds.extents*scale+Vector3.one*padding;
Check(paddedEnvelope.x>aabbExtent.x||paddedEnvelope.y>aabbExtent.y||paddedEnvelope.z>aabbExtent.z,"full per-axis padding may exceed separately padded AABB envelope");
var closeCenter=rawBounds;closeCenter.center+=new Vector3(.0001f,0,0);
object offsetAxes;Check(Construct(localBounds,matrix,closeCenter,scale,padding,true,false,out offsetAxes)&&Near(Center(offsetAxes),matrix.MultiplyPoint3x4(localBounds.center),.00001f),"accepted small world-bound epsilon never substitutes raw center for OBB center");
var mirrored=Matrix4x4.TRS(new Vector3(-20,4,12),rotation,new Vector3(-2,3,.5f));
object mirroredAxes;Check(Construct(localBounds,mirrored,Envelope(localBounds,mirrored),scale,padding,true,false,out mirroredAxes),"negative scale is valid without shear");
Fallback(localBounds,matrix,rawBounds,scale,padding,false,false,"disabled setting");
Fallback(localBounds,matrix,rawBounds,scale,padding,true,true,"static batching");
var shear=Matrix4x4.identity;shear.m01=.02f;
Fallback(localBounds,shear,Envelope(localBounds,shear),scale,padding,true,false,"normalized-axis shear");
var nonfinite=matrix;nonfinite.m02=float.NaN;
Fallback(localBounds,nonfinite,rawBounds,scale,padding,true,false,"nonfinite matrix");
var infiniteLocal=localBounds;infiniteLocal.center=new Vector3(float.PositiveInfinity,0,0);
Fallback(infiniteLocal,matrix,rawBounds,scale,padding,true,false,"nonfinite local center");
var degenerate=Matrix4x4.TRS(Vector3.zero,rotation,new Vector3(1,0,1));
Fallback(localBounds,degenerate,Envelope(localBounds,degenerate),scale,padding,true,false,"degenerate transformed axis");
var flat=localBounds;flat.size=new Vector3(8,0,1);
Fallback(flat,matrix,Envelope(flat,matrix),scale,padding,true,false,"degenerate local bounds");
var shifted=rawBounds;shifted.center+=Vector3.right;
Fallback(localBounds,matrix,shifted,scale,padding,true,false,"custom shifted world bounds");
var smaller=rawBounds;smaller.extents=rawBounds.extents*.9f;
Fallback(localBounds,matrix,smaller,scale,padding,true,false,"scaled local box exceeds raw world envelope");
var larger=rawBounds;larger.extents=rawBounds.extents*1.1f;
Fallback(localBounds,matrix,larger,scale,padding,true,false,"custom larger world bounds fail both-way envelope agreement");
var nonfiniteRaw=rawBounds;nonfiniteRaw.center=new Vector3(float.NaN,rawBounds.center.y,rawBounds.center.z);
object rawFallback;Check(!Construct(localBounds,matrix,nonfiniteRaw,scale,padding,true,false,out rawFallback)&&float.IsNaN(Center(rawFallback).x),"nonfinite raw bounds reject orientation and preserve fallback center");
var identityLocal=new Bounds(new Vector3(3,5,7),new Vector3(2,4,6));
object identityAxes;Check(Construct(identityLocal,Matrix4x4.identity,identityLocal,1,0,true,false,out identityAxes)&&Near(Center(identityAxes),identityLocal.center)&&Near(Axis(identityAxes,"x"),Vector3.right),"identity rotation and zero padding remain valid");
var result="ORIENTED_BOUNDS_CPU_PASS checks="+checks+"; rotation, nonuniform/mirrored scale, full padding, packed world center, shear/static batching/nonfinite/degenerate/custom-bound rejection and disabled AABB fallback. CPU-only; no shader or in-game acceptance.";
System.IO.File.WriteAllText("@@OUT@@/oriented-bounds-cpu-fixture-"+assembly.GetName().Version.ToString(3)+".txt",result);return result;
