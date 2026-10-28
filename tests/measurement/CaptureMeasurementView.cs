// Existing GameView render texture only, outside timed capture. Never desktop pixels, Focus, or Camera.Render.
var capture=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementCapture") as Dictionary<string,object>;
if(capture!=null&&capture.ContainsKey("active")&&(bool)capture["active"])throw new InvalidOperationException("Finish timed capture before image readback");
if(!EditorApplication.isPlaying||!EditorApplication.isPaused)throw new InvalidOperationException("Paused Play Mode required for non-timed image readback");
var loader=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementPlugin") as Dictionary<string,object>;
if(loader!=null&&loader.ContainsKey("assembly")){
    var pluginType=((Assembly)loader["assembly"]).GetType("FuckThisCulling.Plugin",true);
    if(pluginType.GetField("ActiveRuntimeMeasurement",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic).GetValue(null)!=null)throw new InvalidOperationException("Stop all runtime measurements before image readback");
}
string label=AppDomain.CurrentDomain.GetData("FuckThisCulling.MeasurementViewLabel") as string??"customs-initial-view";
if(string.IsNullOrWhiteSpace(label)||label=="."||label==".."||label.Trim()!=label||label.IndexOfAny(System.IO.Path.GetInvalidFileNameChars())>=0||label.Contains("/")||label.Contains("\\"))throw new InvalidOperationException("Invalid local capture label");
string path="@@OUT@@/measurement/"+label+".png";
if(System.IO.File.Exists(path)||System.IO.File.Exists(path+".metadata.txt"))throw new InvalidOperationException("Refusing to overwrite image evidence: "+path);
var type=typeof(EditorApplication).Assembly.GetType("UnityEditor.GameView",true);
// Confirmed in UnityEditor 2022.3.43f1 via MCP: private GameView.m_RenderTexture: RenderTexture.
var field=type.GetField("m_RenderTexture",BindingFlags.Instance|BindingFlags.NonPublic);
if(field==null)throw new NotSupportedException("This Editor does not expose the inspected GameView texture field");
var camera=Camera.main;
if(camera==null||camera.name!="FPS Camera")throw new InvalidOperationException("FPS Camera required");
var candidates=Resources.FindObjectsOfTypeAll(type).Select(w=>new{window=w,texture=field.GetValue(w) as RenderTexture}).Where(x=>x.texture!=null&&x.texture.IsCreated()&&x.texture.width==camera.pixelWidth&&x.texture.height==camera.pixelHeight).ToArray();
if(candidates.Length!=1)throw new InvalidOperationException("Expected one existing FPS-resolution GameView render texture; found "+candidates.Length+". No window creation, repaint, extra render, or desktop fallback.");
var rt=candidates[0].texture;var previous=RenderTexture.active;
var texture=new Texture2D(rt.width,rt.height,TextureFormat.RGBA32,false);
try{
    RenderTexture.active=rt;texture.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0,false);texture.Apply(false,false);
    System.IO.File.WriteAllBytes(path,texture.EncodeToPNG());
    System.IO.File.WriteAllText(path+".metadata.txt","classification=editor-real-map-no-bots\nsource=existing UnityEditor.GameView.m_RenderTexture; not OS desktop; no camera render or repaint\nfreshness=last existing GameView image; frame freshness not independently established\nlabel="+label+"\nframeAtRead="+Time.frameCount+"\nqpcAtRead="+System.Diagnostics.Stopwatch.GetTimestamp()+"\nqpcFrequency="+System.Diagnostics.Stopwatch.Frequency+"\nwindowId="+candidates[0].window.GetInstanceID()+"\ntextureId="+rt.GetInstanceID()+"\ntextureName="+rt.name+"\nresolution="+rt.width+"x"+rt.height+"\nformat="+rt.format+"\nmsaa="+rt.antiAliasing+"\nreadPixelsOrigin=Unity lower-left; no manual image flip\ncamera="+camera.name+"\nposition="+camera.transform.position.ToString("R")+"\nrotation="+camera.transform.rotation.ToString("R")+"\n");
    return "Existing actual GameView render-texture readback (not desktop evidence): "+path;
}finally{RenderTexture.active=previous;Object.DestroyImmediate(texture);}
