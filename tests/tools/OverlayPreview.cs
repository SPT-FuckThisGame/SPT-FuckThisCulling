// Synthetic UI preview of the real panel. Never starts Play Mode or a raid.
const string key="FuckThisCulling.OverlayPreview019";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Inspect/close existing overlay preview before recreating");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
var a=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var ht=a.GetType("FuckThisCulling.Overlay.OverlayHistory",true);var it=ht.GetNestedType("Input",flags);var pt=a.GetType("FuckThisCulling.Overlay.OverlayPanel",true);
var history=Activator.CreateInstance(ht,true);var panel=Activator.CreateInstance(pt,true);object input=Activator.CreateInstance(it);
void Set(string n,object value){var f=it.GetField(n,flags);f.SetValue(input,Convert.ChangeType(value,f.FieldType));}
double total=0,gpu=0;long writes=0,hides=0,reveals=0,samples=0;
for(int i=0;i<=3600;i++)
{
    double t=i/120.0;bool turning=t>9&&t<13;double cost=.08+.04*(1+Math.Sin(t*.7))+(turning?.35:0);
    total+=cost;gpu+=.04;samples++;if(turning){writes+=30;hides+=20;reveals+=10;}else if(i%37==0){writes+=3;hides+=2;reveals++;}
    Set("Active",true);Set("GpuEnabled",false);Set("Prepare",total*.15);Set("Consume",total*.7);Set("Callback",total*.15);Set("Gpu",gpu);Set("GpuSamples",samples);
    Set("Writes",writes);Set("Hides",hides);Set("Reveals",reveals);Set("Accepted",samples);Set("Submitted",samples);Set("HasResult",true);Set("Age",turning?3:2);
    Set("Hidden",(int)(310000+6000*Math.Sin(t*.2)));Set("Eligible",348000);
    ht.GetMethod("Observe",flags).Invoke(history,new object[]{t,turning?11.5:8.3+Math.Sin(t)*.4,input});
}
pt.GetMethod("Refresh",flags).Invoke(panel,new object[]{history,30.0,"D · Hi-Z replacement","GPU change mask · Every frame · Shadows kept","",false});
var window=ScriptableObject.CreateInstance<EditorWindow>();window.titleContent=new GUIContent("Overlay preview — synthetic data");window.position=new Rect(100,140,500,366);
var state=new Dictionary<string,object>{{"window",window},{"panel",panel},{"history",history},{"type",pt},{"error",""}};AppDomain.CurrentDomain.SetData(key,state);
var container=new UnityEngine.UIElements.IMGUIContainer(()=>{
    try{pt.GetMethod("Draw",flags).Invoke(panel,null);}catch(Exception e){state["error"]=e.ToString();}
});container.style.width=500;container.style.height=366;window.rootVisualElement.Add(container);window.ShowUtility();window.Repaint();
return "Opened real read-only overlay with synthetic 30-second history. No gameplay or camera settings changed.";
