const string key="FuckThisCulling.OverlayPreview019";var state=AppDomain.CurrentDomain.GetData(key) as Dictionary<string,object>;
if(state==null)return "No overlay preview open";
((EditorWindow)state["window"]).Close();((IDisposable)state["panel"]).Dispose();AppDomain.CurrentDomain.SetData(key,null);
return "Overlay preview closed; graph textures released.";
