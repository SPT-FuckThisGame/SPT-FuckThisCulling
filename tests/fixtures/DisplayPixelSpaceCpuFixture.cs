// CPU-only: installed native output methods and pure mapping resolver. No render,
// active SSAA component, scene stepping, asset import or GPU dispatch.
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
const BindingFlags statics=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
// Standalone (no kit): the moved type when present, else the pre-WP3.1 VisibilityEngine members.
var detailPixelType=assembly.GetType("FuckThisCulling.Engine.DetailPixelSpace")??assembly.GetType("FuckThisCulling.Engine.VisibilityEngine",true);
var resolver=detailPixelType.GetMethod("ResolveDetailDisplaySize",statics);
int checks=0;void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Display pixel CPU fixture: "+why);}
Vector2 Resolve(bool ssaa,Vector2 output,Vector2 screen,Rect rect,Vector2 source)=>(Vector2)resolver.Invoke(null,new object[]{ssaa,output,screen,rect,source});
var full=new Vector2(3840,2160);var input=new Vector2(2560,1440);var crop=new Rect(0,0,2f/3f,2f/3f);
Check(Resolve(true,full,full,crop,input)==full,"native SSAA two-thirds input crop does not shrink display dimensions");
Check(Resolve(true,full,full,new Rect(0,0,1,1),full)==full,"native/TAA full viewport uses native output");
Check(Resolve(false,Vector2.zero,full,new Rect(.5f,0,.5f,1),new Vector2(1920,2160))==new Vector2(1920,2160),"genuine non-SSAA half viewport remains half display");
Check(Resolve(false,Vector2.zero,full,new Rect(0,0,1,1),input)==full,"non-SSAA same-aspect scaled target retains screen pixel mapping");
Check(Resolve(true,Vector2.zero,full,crop,input)==Vector2.zero,"invalid native output fails open rather than input fallback");
Check(Resolve(true,new Vector2(float.NaN,2160),full,crop,input)==Vector2.zero,"nonfinite output fails open");
Check(Resolve(true,new Vector2(3840,1000),full,crop,input)==Vector2.zero,"mismatched native output aspect fails open");
Check(Resolve(false,Vector2.zero,full,new Rect(0,0,0,1),input)==Vector2.zero,"zero viewport fails open");
Check(Resolve(false,Vector2.zero,full,new Rect(0,0,1,1),new Vector2(0,1440))==Vector2.zero,"zero source fails open");
Check(Resolve(false,Vector2.zero,full,new Rect(float.NaN,0,1,1),input)==Vector2.zero,"nonfinite viewport fails open");
Check(Resolve(false,Vector2.zero,full,new Rect(0,0,2,1),input)==Vector2.zero,"unsupported viewport fails open");
// Installed SSAAImpl.GetOutput* has no instance dereferences: Cecil inspection
// confirms each body is just Screen.get_width/height; return. An uninitialized
// managed wrapper avoids Unity Awake/OnEnable and any rendering setup.
var nativeType=typeof(global::SSAA).Assembly.GetType("SSAAImpl",true);
var native=System.Runtime.Serialization.FormatterServices.GetUninitializedObject(nativeType);
int nativeWidth=(int)nativeType.GetMethod("GetOutputWidth",flags).Invoke(native,null);
int nativeHeight=(int)nativeType.GetMethod("GetOutputHeight",flags).Invoke(native,null);
Check(nativeWidth==Screen.width&&nativeHeight==Screen.height,"actual installed native output API is full Screen dimensions");
Check(typeof(global::SSAA).GetMethod("GetOutputWidth",flags)!=null&&typeof(global::SSAA).GetMethod("GetOutputHeight",flags)!=null,"public SSAA output provider contract exists");
var result="DISPLAY_PIXEL_SPACE_CPU_PASS checks="+checks+"; native output API, SSAA input-crop separation, real viewport fallback and invalid/aspect fail-open. No client render or visual acceptance.";
System.IO.File.WriteAllText("@@OUT@@/display-pixel-space-cpu.txt",result);return result;
