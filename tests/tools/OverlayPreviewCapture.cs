var state=AppDomain.CurrentDomain.GetData("FuckThisCulling.OverlayPreview019") as Dictionary<string,object>;
if(state==null)throw new Exception("Preview absent");if((string)state["error"]!="")throw new Exception((string)state["error"]);
var window=(EditorWindow)state["window"];var r=window.position;
var colors=UnityEditorInternal.InternalEditorUtility.ReadScreenPixel(new Vector2(r.x,r.y),Mathf.RoundToInt(r.width),Mathf.RoundToInt(r.height));
var image=new Texture2D(Mathf.RoundToInt(r.width),Mathf.RoundToInt(r.height),TextureFormat.RGBA32,false);image.SetPixels(colors);image.Apply();
string output="@@OUT@@/overlay-preview.png";System.IO.File.WriteAllBytes(output,image.EncodeToPNG());Object.DestroyImmediate(image);
return "Saved synthetic real-panel screenshot: "+output;
