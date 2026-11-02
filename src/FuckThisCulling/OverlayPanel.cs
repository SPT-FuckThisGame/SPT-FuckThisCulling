using System;
using System.Globalization;
using UnityEngine;

namespace FuckThisCulling
{
    public enum OverlayCorner { TopLeft,TopRight,BottomLeft,BottomRight }

    // Repaint only: four cached graph textures and cached labels. No controls,
    // GUILayout traversal, mouse handling, scene queries or per-repaint history work.
    internal sealed class OverlayPanel : IDisposable
    {
        internal const int Width=500,NormalHeight=366;
        const int PlotWidth=468,PlotHeight=36;
        static readonly Color Ink=new Color(.035f,.05f,.075f,.96f),White=new Color(.91f,.95f,1),Muted=new Color(.61f,.69f,.79f);
        static readonly Color32 FrameColor=new Color32(151,197,255,255),CpuColor=new Color32(255,201,103,255),HideColor=new Color32(81,211,205,255),RevealColor=new Color32(255,147,116,255),WriteColor=new Color32(211,216,236,255);
        readonly Texture2D[] plots=new Texture2D[4];
        readonly Color32[] pixels=new Color32[PlotWidth*PlotHeight];
        readonly string caption="Hi-Z Culling "+typeof(Plugin).Assembly.GetName().Version.ToString(3);
        GUIStyle title,left,right,small,smallRight;
        string mode="",policy="",frame="Collecting...",cpu="Collecting...",writes="-- writes",hides="-- hide",reveals="-- reveal",hidden="No Hi-Z registry",health="",footer="",warning="";
        string frameScale="",cpuScale="",changeScale="";
        internal int Height=>NormalHeight+(warning.Length>0?24:0);
        internal static Rect Placement(int screenWidth,int screenHeight,float setting,OverlayCorner corner,int height)
        {
            float scale=Mathf.Clamp(screenHeight/1080f,.75f,2f)*Mathf.Clamp(setting,.65f,1.75f);
            scale=Mathf.Min(scale,Mathf.Max(.1f,(screenWidth-24f)/Width),Mathf.Max(.1f,(screenHeight-24f)/height));
            float w=Width*scale,h=height*scale;
            bool right=corner==OverlayCorner.TopRight||corner==OverlayCorner.BottomRight;
            bool bottom=corner==OverlayCorner.BottomLeft||corner==OverlayCorner.BottomRight;
            return new Rect(right?screenWidth-12-w:12,bottom?screenHeight-12-h:12,w,h);
        }
        static string N(double value,string format="0.00")=>value.ToString(format,CultureInfo.InvariantCulture);
        static string Count(int n)=>n>=1000000?N(n/1000000.0,"0.0")+"m":n>=1000?N(n/1000.0,"0.0")+"k":n.ToString(CultureInfo.InvariantCulture);
        static float Scale(float maximum,float minimum)
        {
            float target=Mathf.Max(minimum,maximum*1.12f);
            float power=Mathf.Pow(10,Mathf.Floor(Mathf.Log10(target))),v=target/power;
            return (v<=1?1:v<=2?2:v<=5?5:10)*power;
        }
        internal void Refresh(OverlayHistory history,double now,string modeText,string policyText,string warningText,bool frozen)
        {
            mode=modeText;policy=policyText;warning=warningText??"";
            var s=history.Summarize(now,5);
            bool ready=s.Frames>0;
            frame=ready?N(s.FrameMs,"0.0")+" ms avg   "+(s.FrameMs>0?N(1000/s.FrameMs,"0"):"--")+" FPS   "+N(s.FramePeak,"0.0")+" peak":"Collecting frame history...";
            cpu=ready?N(s.CpuMs,"0.000")+" ms avg   "+N(s.CpuPeak,"0.000")+" peak":"Collecting cost history...";
            writes=ready?N(s.Writes,"0")+" writes":"-- writes";hides=ready?N(s.Hides,"0")+" hide":"-- hide";reveals=ready?N(s.Reveals,"0")+" reveal":"-- reveal";
            hidden=s.Active&&s.Eligible>0?Count(s.Hidden)+" / "+Count(s.Eligible)+"   "+N(100.0*s.Hidden/s.Eligible,"0.0")+"%"+(s.PcHidden>0?"  (PC "+Count(s.PcHidden)+")":""):"No Hi-Z registry";
            string gpu=!s.Active?"Hi-Z inactive":!s.GpuEnabled?"GPU timing off":s.GpuSamples==0?"GPU timing waiting":"GPU "+N(s.GpuPerQuery,"0.000")+" ms/query";
            health=frozen?gpu+"   |   Frozen visibility; queries stopped":gpu+(s.HasAge?"   |   Age "+N(s.Age,"0.0")+"f":"   |   Awaiting results")+"   Pose-held "+N(s.HeldPercent,"0")+"%   Busy "+N(s.BusyPercent,"0")+"%";
            if(s.Errors>0)warning="Readback errors in history: "+s.Errors;
            footer="5 s stats   |   30 s graphs   |   250 ms bins   |   Counts, not draw calls";
            float maxFrame=0,maxCpu=0,maxChanges=0;
            for(int i=0;i<history.Count;i++){
                var b=history.Get(i);if(b.Frames==0||b.End<=now-OverlayHistory.Window)continue;
                maxFrame=Mathf.Max(maxFrame,(float)(b.FrameMs/b.Frames));maxCpu=Mathf.Max(maxCpu,(float)(b.CpuMs/b.Frames));
                maxChanges=Mathf.Max(maxChanges,(float)(b.Writes/(b.End-b.Start)));
            }
            float fy=Scale(maxFrame,16),cy=Scale(maxCpu,.25f),wy=Scale(maxChanges,10);
            frameScale="0–"+N(fy,"0.#")+" ms";cpuScale="0–"+N(cy,"0.##")+" ms";changeScale="0–"+N(wy,"0")+" /s";
            Plot(history,now,0,fy);Plot(history,now,1,cy);Plot(history,now,2,wy);Plot(history,now,3,100);
        }
        void Pixel(int x,int y,Color32 color)
        {if((uint)x<PlotWidth&&(uint)y<PlotHeight)pixels[y*PlotWidth+x]=color;}
        void Line(int x0,int y0,int x1,int y1,Color32 color)
        {
            if(x1<0||x0>=PlotWidth)return;
            int dx=Math.Abs(x1-x0),sx=x0<x1?1:-1,dy=-Math.Abs(y1-y0),sy=y0<y1?1:-1,error=dx+dy;
            while(true){Pixel(x0,y0,color);Pixel(x0,y0+1,color);if(x0==x1&&y0==y1)break;int twice=2*error;if(twice>=dy){error+=dy;x0+=sx;}if(twice<=dx){error+=dx;y0+=sy;}}
        }
        static double Value(OverlayHistory.Bin b,int kind,int series)
        {
            if(kind==0)return b.FrameMs/b.Frames;
            if(kind==1)return b.CpuMs/b.Frames;
            if(kind==3)return b.HiddenPercent/b.Frames;
            return (series==0?b.Writes:series==1?b.Hides:b.Reveals)/(b.End-b.Start);
        }
        void Plot(OverlayHistory history,double now,int kind,float ymax)
        {
            var bg=new Color32(12,20,30,255);for(int i=0;i<pixels.Length;i++)pixels[i]=bg;
            var grid=new Color32(40,53,69,255);
            for(int y=0;y<PlotHeight;y+=PlotHeight/2)for(int x=0;x<PlotWidth;x++)Pixel(x,y,grid);
            for(int x=0;x<PlotWidth;x+=PlotWidth/3)for(int y=0;y<PlotHeight;y++)Pixel(x,y,grid);
            int seriesCount=kind==2?3:1;
            for(int series=0;series<seriesCount;series++)
            {
                bool prior=false;int px=0,py=0;
                var color=kind==0?FrameColor:kind==1?CpuColor:kind==3?HideColor:series==0?WriteColor:series==1?HideColor:RevealColor;
                for(int i=0;i<history.Count;i++)
                {
                    var b=history.Get(i);
                    if(b.End<=now-OverlayHistory.Window||b.Frames==0||kind==3&&!b.Active){prior=false;continue;}
                    int x=Mathf.RoundToInt((float)((b.End-(now-OverlayHistory.Window))/OverlayHistory.Window)*(PlotWidth-1));
                    int y=Mathf.RoundToInt(Mathf.Clamp01((float)Value(b,kind,series)/ymax)*(PlotHeight-3));
                    if(prior)Line(px,py,x,y,color);else{Pixel(x,y,color);Pixel(x,y+1,color);}
                    prior=true;px=x;py=y;
                }
            }
            if(plots[kind]==null)plots[kind]=new Texture2D(PlotWidth,PlotHeight,TextureFormat.RGBA32,false){name="Hi-Z overlay history",hideFlags=HideFlags.HideAndDontSave,filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            plots[kind].SetPixels32(pixels);plots[kind].Apply(false,false);
        }
        void Styles()
        {
            if(title!=null)return;
            title=new GUIStyle(GUI.skin.label){fontSize=15,fontStyle=FontStyle.Bold,alignment=TextAnchor.MiddleLeft,clipping=TextClipping.Clip};title.normal.textColor=White;
            left=new GUIStyle(title){fontSize=12,fontStyle=FontStyle.Normal};
            right=new GUIStyle(left){alignment=TextAnchor.MiddleRight};
            small=new GUIStyle(left){fontSize=11};small.normal.textColor=Muted;
            smallRight=new GUIStyle(small){alignment=TextAnchor.MiddleRight};
        }
        static void Fill(Rect rect,Color color)
        {GUI.color=color;GUI.DrawTexture(rect,Texture2D.whiteTexture);GUI.color=Color.white;}
        void Row(int index,string label,string value,string scale)
        {
            float y=60+65*index;
            GUI.Label(new Rect(16,y,245,18),label,left);
            if(index==2)
            {
                var saved=GUI.contentColor;
                GUI.contentColor=WriteColor;GUI.Label(new Rect(180,y,120,18),writes,right);
                GUI.contentColor=HideColor;GUI.Label(new Rect(300,y,85,18),hides,right);
                GUI.contentColor=RevealColor;GUI.Label(new Rect(385,y,99,18),reveals,right);GUI.contentColor=saved;
            }
            else GUI.Label(new Rect(170,y,314,18),value,right);
            if(plots[index]!=null)GUI.DrawTexture(new Rect(16,y+21,PlotWidth,PlotHeight),plots[index]);
            GUI.Label(new Rect(24,y+22,115,16),scale,small);
        }
        internal void Draw()
        {
            Styles();var saved=GUI.color;var content=GUI.contentColor;var background=GUI.backgroundColor;
            try
            {
                GUI.color=GUI.contentColor=Color.white;
                Fill(new Rect(0,0,Width,Height),Ink);Fill(new Rect(0,0,3,Height),new Color(.25f,.65f,.85f));
                GUI.Label(new Rect(16,10,215,23),caption,title);GUI.Label(new Rect(220,10,264,23),mode,right);
                GUI.Label(new Rect(16,35,468,18),policy,small);
                Row(0,"Game frame interval",frame,frameScale);Row(1,"Hi-Z CPU / frame (excl. UI)",cpu,cpuScale);
                Row(2,"Renderer changes / s","",changeScale);Row(3,"Hidden · all eligible renderers",hidden,"0–100%");
                GUI.Label(new Rect(16,320,468,18),health,small);GUI.Label(new Rect(16,342,468,16),footer,small);
                if(warning.Length>0){Fill(new Rect(12,365,476,21),new Color(.29f,.20f,.08f));GUI.Label(new Rect(18,366,464,18),warning,left);}
            }
            finally{GUI.color=saved;GUI.contentColor=content;GUI.backgroundColor=background;}
        }
        public void Dispose()
        {
            for(int i=0;i<plots.Length;i++)if(plots[i]!=null){if(Application.isPlaying)UnityEngine.Object.Destroy(plots[i]);else UnityEngine.Object.DestroyImmediate(plots[i]);plots[i]=null;}
        }
    }
}
