// Editor bridge method body; validates the built runtime methods, not a reimplementation.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
@@FIXTURE_KIT@@
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
int assertions=0;
void Check(bool okay,string what){assertions++;if(!okay)throw new Exception("Ownership fixture: "+what);}
// Entries not overridden take their real defaults; this fixture formerly bound only these four (the engine falls back to constants for the rest), so pin them and keep hidden LOD groups off.
var settings=KitSettings(assembly,("KeepShadows",true),("MotionDistance",1.5f),("MotionAngle",8f),("MaxAge",6),("DisableHiddenLodGroups",false));
var host=KitHost(assembly,null,0);var engine=KitEngine(assembly,3,settings,host,null);
var keep=KitGet(settings,"KeepShadows");
// The gate is captured at construction by the engine and its components; KitUseGate swaps every holder (engine, disabled-LOD controller, shadow policy, follow lanes, gate-hold tracker, behind, suppression).
// The kit initializes the full registry; restore the minimal uninitialized state this fixture always ran with.
KitUseGate(engine,null);KitSet(KitPipeline(engine),"_slots",null);KitSet(KitPipeline(engine),"_mask",0);KitSetGeneration(engine,0);KitSet(engine,"_core.Registry._open",false);
var cube=GameObject.CreatePrimitive(PrimitiveType.Cube);cube.name="FuckThisCulling ownership fixture";cube.layer=31;cube.transform.position=new Vector3(30000,10000,0);
var renderer=cube.GetComponent<MeshRenderer>();KitInjectEntry(engine,renderer,1);
bool DisabledHide()=>(bool)KitCall(KitLedger(engine),"DisabledHide",0);
void SetPc(bool pc)=>KitCall(KitRegistry(engine),"SetPcMembership",0,pc,false);
var cameraObject=new GameObject("FuckThisCulling fixture camera");var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<31;camera.transform.position=new Vector3(30000,10000,-5);camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.nearClipPlane=.1f;camera.farClipPlane=10;
var rt=new RenderTexture(64,64,24,RenderTextureFormat.ARGB32);rt.Create();camera.targetTexture=rt;
var matShader=Shader.Find("Hidden/Internal-Colored");if(matShader==null)throw new Exception("Fixture unlit shader unavailable");
var material=new Material(matShader);material.SetColor("_Color",Color.red);material.SetInt("_Cull",0);renderer.sharedMaterial=material;
int Pixels()
{
    camera.Render();var previous=RenderTexture.active;var image=new Texture2D(64,64,TextureFormat.RGB24,false);
    try{RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,64,64),0,0);image.Apply();return image.GetPixels32().Count(c=>c.r>32);}
    finally{RenderTexture.active=previous;Object.DestroyImmediate(image);}
}
try
{
    renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
    int visiblePixels=Pixels();Check(visiblePixels>0,"baseline cube visible");
    renderer.enabled=false;KitHide(engine,0);Check(!KitOwned(engine,0),"external disabled renderer never acquired");renderer.enabled=true;
    KitHide(engine,0);Check(renderer.enabled&&renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"preserve shadow policy");
    long writes=KitStat(engine,"StateWrites");KitHide(engine,0);Check(KitStat(engine,"StateWrites")==writes,"duplicate hide does not write again");
    int shadowOnlyPixels=Pixels();Check(shadowOnlyPixels==0,"ShadowsOnly removes camera colour output");
    KitRestoreAll(engine);Check(renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On&&!renderer.forceRenderingOff,"shadow mode restored");Check(Pixels()==visiblePixels,"colour output restored exactly");
    KitSet(keep,"_typedValue",false);KitHide(engine,0);Check(renderer.forceRenderingOff&&renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.On,"explicit shadow suppression policy");Check(Pixels()==0,"forceRenderingOff removes colour output");KitRestoreAll(engine);Check(!renderer.forceRenderingOff,"force flag restored");
    KitSet(keep,"_typedValue",true);KitHide(engine,0);renderer.enabled=false;KitRestoreAll(engine);Check(!renderer.enabled,"external disable preserved during restore");renderer.enabled=true;
    KitHide(engine,0);renderer.forceRenderingOff=true;KitRestoreAll(engine);Check(renderer.forceRenderingOff,"external force flag preserved during ShadowsOnly ownership");renderer.forceRenderingOff=false;
    Check(KitOwnedCount(engine)==0&&KitSuppressed(engine)[1]==0,"ownership empty after restoration");
    // PC details FTC hides use PC's own enabled=false (off Unity's culling scene) unless ShadowsOnly preservation or another known enabled writer applies.
    var gateType=assembly.GetType("FuckThisCulling.PerfectCulling.PcGeometryGate",true);var gate=Activator.CreateInstance(gateType,true);
    var gateDetails=(HashSet<Renderer>)KitGet(gate,"_details");var gateExternal=(HashSet<Renderer>)KitGet(gate,"_externalEnabledWriters");
    var shadowOn=UnityEngine.Rendering.ShadowCastingMode.On;
    KitUseGate(engine,gate);KitSet(keep,"_typedValue",false);renderer.enabled=true;renderer.forceRenderingOff=false;renderer.shadowCastingMode=shadowOn;
    Check(!(bool)KitCall(gate,"CanDisable",renderer)&&!(bool)KitCall(gate,"CanDisable",(Renderer)null),"CanDisable rejects renderers outside PC details and null");
    gateDetails.Add(renderer);SetPc(true);Check((bool)KitCall(gate,"CanDisable",renderer),"CanDisable accepts a PC detail without external enabled writers");
    long pcWrites=KitStat(engine,"StateWrites");KitHide(engine,0);
    Check(KitOwned(engine,0)&&!renderer.enabled&&!renderer.forceRenderingOff&&DisabledHide()&&renderer.shadowCastingMode==shadowOn,"PC detail hides with enabled=false and no force-off");
    Check(KitStat(engine,"StateWrites")==pcWrites+1&&Pixels()==0,"disabled PC detail is one write and removes colour output");
    KitRestoreAll(engine);Check(renderer.enabled&&!renderer.forceRenderingOff&&!DisabledHide()&&!KitOwned(engine,0),"restore re-enables disabled PC detail and clears the flag");
    Check(KitStat(engine,"StateWrites")==pcWrites+2&&Pixels()==visiblePixels,"PC detail restore is one write and colour output returns");
    KitHide(engine,0);renderer.enabled=true;pcWrites=KitStat(engine,"StateWrites");KitRestoreAll(engine);
    Check(renderer.enabled&&!renderer.forceRenderingOff&&!DisabledHide()&&!KitOwned(engine,0),"externally re-enabled PC detail is relinquished, not disabled again");
    Check(KitStat(engine,"StateWrites")==pcWrites&&KitOwnedCount(engine)==0,"relinquished PC detail restore performs no writes");
    gateExternal.Add(renderer);Check(!(bool)KitCall(gate,"CanDisable",renderer),"CanDisable rejects PC detail with a known external enabled writer");
    KitHide(engine,0);Check(KitOwned(engine,0)&&renderer.enabled&&renderer.forceRenderingOff&&!DisabledHide(),"externally written PC detail keeps forceRenderingOff hide");
    KitRestoreAll(engine);Check(renderer.enabled&&!renderer.forceRenderingOff,"force-off hide of externally written PC detail restores");gateExternal.Remove(renderer);
    gateDetails.Remove(renderer);Check(!(bool)KitCall(gate,"CanDisable",renderer),"CanDisable rejects renderer removed from PC details");
    KitHide(engine,0);Check(renderer.enabled&&renderer.forceRenderingOff&&!DisabledHide(),"PC-flagged entry outside gate details keeps forceRenderingOff");KitRestoreAll(engine);
    SetPc(false);KitHide(engine,0);Check(renderer.enabled&&renderer.forceRenderingOff&&!DisabledHide(),"non-PC renderer keeps forceRenderingOff");KitRestoreAll(engine);Check(renderer.enabled&&!renderer.forceRenderingOff,"non-PC force-off restores");
    gateDetails.Add(renderer);SetPc(true);KitSet(keep,"_typedValue",true);renderer.shadowCastingMode=shadowOn;
    KitHide(engine,0);Check(KitOwned(engine,0)&&renderer.enabled&&!renderer.forceRenderingOff&&!DisabledHide()&&renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"shadow-preserving PC detail uses ShadowsOnly, not enabled=false");
    KitRestoreAll(engine);Check(renderer.enabled&&!renderer.forceRenderingOff&&renderer.shadowCastingMode==shadowOn,"ShadowsOnly PC detail restores");
    gateDetails.Clear();SetPc(false);KitUseGate(engine,null);
    KitSet(KitPipeline(engine),"_width",64);KitSet(KitPipeline(engine),"_height",64);KitSet(KitPipeline(engine),"_mask",camera.cullingMask);KitSetGeneration(engine,1);
    var slot=KitNewQuerySlot(engine);KitSet(slot,"frame",Time.frameCount);KitSet(slot,"generation",1);KitSet(slot,"position",camera.transform.position);KitSet(slot,"rotation",camera.transform.rotation);KitSet(slot,"projection",camera.projectionMatrix);
    Check((string)KitCall(engine,"Stale",slot,camera)=="","current pose accepted");
    camera.transform.position+=Vector3.right*.5f;Check((string)KitCall(engine,"Stale",slot,camera)=="","permissive translation accepted");
    camera.transform.position+=Vector3.right*10;Check((string)KitCall(engine,"Stale",slot,camera)=="translation/cut","translation cut rejected");camera.transform.position=(Vector3)KitGet(slot,"position");
    camera.transform.rotation=Quaternion.Euler(0,90,0);Check((string)KitCall(engine,"Stale",slot,camera)=="rotation/cut","rotation cut rejected");camera.transform.rotation=(Quaternion)KitGet(slot,"rotation");
    camera.fieldOfView=20;Check((string)KitCall(engine,"Stale",slot,camera)=="projection","FOV change rejected");camera.fieldOfView=60;
    KitSet(slot,"frame",Time.frameCount-7);Check((string)KitCall(engine,"Stale",slot,camera)=="age","old frame rejected");
    var result=$"OWNERSHIP_FIXTURE_PASS assertions={assertions}, baselinePixels={visiblePixels}, shadowsOnlyPixels={shadowOnlyPixels}; actual built Hide/RestoreAll/Stale methods and PcGeometryGate.CanDisable, no gameplay hooks. PC details hide with enabled=false (restore, relinquish on external re-enable, force-off for external enabled writers/non-PC, ShadowsOnly when shadows are preserved). Camera colour output verified; live draw counts/shadow reception remain unverified.";
    System.IO.File.WriteAllText("@@OUT@@/ownership-fixture.txt",result);return result;
}
finally{KitRestoreAll(engine);camera.targetTexture=null;rt.Release();Object.DestroyImmediate(rt);Object.DestroyImmediate(cameraObject);Object.DestroyImmediate(cube);Object.DestroyImmediate(material);}
