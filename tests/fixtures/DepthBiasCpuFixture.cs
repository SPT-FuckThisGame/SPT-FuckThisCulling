// Synchronous CPU reference for EffectiveDepthBias/DepthOccludes and compact bytes.
// Synthetic GPU projection matrices only: no camera, rendering, dispatch, bundle or DLL load.
// This mirrors HLSL float operation order where practical, not GPU/FMA execution semantics.
int checks=0;
void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Depth bias CPU fixture: "+why);}
bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
int Bits(float value)=>BitConverter.ToInt32(BitConverter.GetBytes(value),0);
Vector4 Coefficients(Matrix4x4 gpu)=>new Vector4(-gpu.m22,gpu.m23,-gpu.m32,gpu.m33);
Matrix4x4 Projection(float near,float far,bool reversed,bool infinite,float horizontal=1f,float vertical=1f)
{
    float a=infinite?(reversed?0f:1f):(reversed?-near/(far-near):far/(far-near));
    float b=infinite?(reversed?near:-near):(reversed?far*near/(far-near):-far*near/(far-near));
    var gpu=Matrix4x4.zero;gpu.m00=horizontal;gpu.m11=vertical;gpu.m22=-a;gpu.m23=b;gpu.m32=-1f;
    return gpu;
}
float Project(Vector4 p,float d)=>(p.x*d+p.y)/(p.z*d+p.w);
float Effective(float bias,float metres,Vector4 p,float nearest)
{
    if(!(metres>0f)||!Finite(metres))return bias;
    if(!Finite(p.x)||!Finite(p.y)||!Finite(p.z)||!Finite(p.w)||!Finite(nearest))return bias;
    float a=p.x,b=p.y,c=p.z,e=p.w;
    float inverseDenominator=nearest*c-a;
    if(!Finite(inverseDenominator)||inverseDenominator==0f)return bias;
    float d=(b-nearest*e)/inverseDenominator;
    float cappedDepth=d+metres;
    if(!Finite(d)||d<=0f||!Finite(cappedDepth)||cappedDepth<=d)return bias;
    float w0=c*d+e,w1=c*cappedDepth+e;
    if(!Finite(w0)||!Finite(w1)||w0<=0f||w1<=0f)return bias;
    float delta=Math.Abs(((a*e-b*c)/w0)*(metres/w1));
    if(!Finite(delta)||delta<=0f)return bias;
    return Math.Min(bias,delta);
}
bool Occludes(float nearest,float farthest,float bias,bool reversed)=>reversed?nearest+bias<farthest:nearest-bias>farthest;
// Independent oracle: double-precision direct clip-space projection subtraction,
// not the determinant/product expression used by Effective. Recover depth from the
// actual quantized nearest input, so float projection rounding is not hidden.
double DirectProjection(Matrix4x4 gpu,double d)=>((double)gpu.m22*(-d)+gpu.m23)/((double)gpu.m32*(-d)+gpu.m33);
double OracleDelta(Matrix4x4 gpu,float nearest,float metres)
{
    double z=nearest;
    double d=((double)gpu.m23-z*gpu.m33)/((double)gpu.m22-z*gpu.m32);
    return Math.Abs(DirectProjection(gpu,d+metres)-DirectProjection(gpu,d));
}
uint LegacyWord(float[] nearest,float[] farthest,float bias,bool reversed)
{
    uint packed=0;
    for(int lane=0;lane<4;lane++)
    {
        bool hidden=reversed?nearest[lane]+bias<farthest[lane]:nearest[lane]-bias>farthest[lane];
        // Depth-only classification has reason=0; compact layout is state:2, reason:6.
        uint state=hidden?1u:0u;packed|=((state&3u)|((0u&63u)<<2))<<(lane*8);
    }
    return packed;
}
uint ReferenceWord(float[] nearest,float[] farthest,float bias,float metres,Vector4 p,bool reversed)
{
    uint packed=0;
    for(int lane=0;lane<4;lane++)
    {
        uint state=Occludes(nearest[lane],farthest[lane],Effective(bias,metres,p,nearest[lane]),reversed)?1u:0u;
        packed|=((state&3u)|((0u&63u)<<2))<<(lane*8);
    }
    return packed;
}
const float legacyBias=1E-05f,cap=.5f;
var names=new List<string>();var projections=new List<Matrix4x4>();var reversedModes=new List<bool>();
foreach(bool reversed in new[]{false,true})foreach(bool infinite in new[]{false,true})
{
    names.Add((reversed?"reversed":"forward")+(infinite?" infinite":" finite"));
    projections.Add(Projection(.1f,1000f,reversed,infinite));reversedModes.Add(reversed);
    names.Add((reversed?"reversed":"forward")+(infinite?" optic infinite":" optic finite"));
    projections.Add(Projection(.35f,1800f,reversed,infinite,6.5f,9f));reversedModes.Add(reversed);
}
for(int index=0;index<projections.Count;index++)
{
    var gpu=projections[index];var p=Coefficients(gpu);bool reversed=reversedModes[index];string name=names[index];
    float near=name.Contains("optic")?.35f:.1f,far=name.Contains("optic")?1800f:1000f;
    Check(Math.Abs(Project(p,near)-(reversed?1f:0f))<2E-7f,name+" near maps to expected NDC endpoint");
    if(!name.Contains("infinite"))Check(Math.Abs(Project(p,far)-(reversed?0f:1f))<2E-7f,name+" finite far maps to expected NDC endpoint");
    else Check(Math.Abs(DirectProjection(gpu,1E12)-(reversed?0d:1d))<1E-11,name+" infinite far approaches expected NDC endpoint");
    foreach(float depth in new[]{2f,17f,250.3f,250.6f,700f})foreach(float metres in new[]{.1f,.5f,2f})
    {
        float nearest=Project(p,depth),actual=Effective(1f,metres,p,nearest);
        double expected=OracleDelta(gpu,nearest,metres);
        Check(expected>0d&&!double.IsNaN(expected)&&!double.IsInfinity(expected),name+" direct projection oracle is valid");
        Check(Math.Abs(actual-expected)<=expected*.002d+1E-12,name+" float metric conversion matches independent double projection difference at "+depth+"m / "+metres+"m");
        Check(Effective(legacyBias,metres,p,nearest)<=legacyBias,name+" cap never enlarges legacy bias");
    }
    float occluder=Project(p,250f),behind06=Project(p,250.6f),behind03=Project(p,250.3f);
    Check(!Occludes(behind06,occluder,legacyBias,reversed),name+" legacy bias keeps box 0.6m behind 250m occluder visible");
    Check(Occludes(behind06,occluder,Effective(legacyBias,cap,p,behind06),reversed),name+" 0.5m cap hides box 0.6m behind 250m occluder");
    Check(!Occludes(behind03,occluder,Effective(legacyBias,cap,p,behind03),reversed),name+" box only 0.3m behind remains visible");
    Check(Bits(Effective(legacyBias,cap,p,Project(p,2f)))==Bits(legacyBias),name+" near 2m bias is bit-identical");
    foreach(float boxDepth in new[]{1.99f,2f,2.00001f,2.001f,2.3f})
    {
        float nearest=Project(p,boxDepth);
        Check(Occludes(nearest,Project(p,2f),Effective(legacyBias,cap,p,nearest),reversed)==Occludes(nearest,Project(p,2f),legacyBias,reversed),name+" near 2m visibility is unchanged");
    }
    var nearests=new[]{Project(p,249f),behind06,behind03,Project(p,2f)};
    var farthests=new[]{occluder,occluder,occluder,Project(p,1.9f)};
    foreach(float disabled in new[]{0f,-0f,-1f,float.NaN,float.PositiveInfinity,float.NegativeInfinity})
    {
        Check(ReferenceWord(nearests,farthests,legacyBias,disabled,p,reversed)==LegacyWord(nearests,farthests,legacyBias,reversed),name+" disabled cap preserves packed depth-only results");
        foreach(float bias in new[]{legacyBias,0f,-0f,-.01f,float.NaN,float.PositiveInfinity,float.NegativeInfinity})
        {
            Check(Bits(Effective(bias,disabled,new Vector4(float.NaN,float.PositiveInfinity,0f,0f),float.NaN))==Bits(bias),"disabled cap returns original bias bytes before invalid-input validation");
            Check(ReferenceWord(nearests,farthests,bias,disabled,p,reversed)==LegacyWord(nearests,farthests,bias,reversed),name+" disabled cap preserves legacy arithmetic and packed bytes for bias "+bias);
        }
    }
    // Avoid a decimal equality boundary: rounding the argument and a comparison
    // intermediate can differ. One percent of this bias exceeds the NDC ULP at .5.
    float smallerGap=legacyBias*.99f,largerGap=legacyBias*1.01f;
    Check(!Occludes(.5f,reversed?.5f+smallerGap:.5f-smallerGap,legacyBias,reversed),name+" gap safely below bias remains visible");
    Check(Occludes(.5f,reversed?.5f+largerGap:.5f-largerGap,legacyBias,reversed),name+" gap safely above bias is occluded");
    Check(ReferenceWord(new[]{behind06,behind03,behind06,behind03},new[]{occluder,occluder,occluder,occluder},legacyBias,cap,p,reversed)==0x00010001u,name+" capped four-lane compact bytes encode hide/visible/hide/visible");
}
// Explicit all-four-coefficient mapping; nonzero e and non-unit c exercise general
// rational projections without assuming perspective w=d or extracting near/far.
var general=Matrix4x4.zero;general.m22=-.7f;general.m23=-.2f;general.m32=-1.3f;general.m33=.4f;
var gp=Coefficients(general);
Check(gp==new Vector4(.7f,-.2f,1.3f,.4f),"DepthProjection uses (-GPU m22,GPU m23,-GPU m32,GPU m33)");
float generalNearest=Project(gp,17f);double generalExpected=OracleDelta(general,generalNearest,cap);
Check(Math.Abs(Effective(1f,cap,gp,generalNearest)-generalExpected)<=generalExpected*.002d+1E-12,"non-unit c and nonzero e match direct projection oracle");
var fps=Coefficients(Projection(.1f,1000f,true,false));var optic=Coefficients(Projection(.35f,1800f,true,false,6.5f,9f));
float opticNearest=Project(optic,250.6f);
Check(Bits(Effective(legacyBias,cap,optic,opticNearest))!=Bits(Effective(legacyBias,cap,fps,Project(fps,250.6f))),"optic-like near/far projection produces its own metric bias");
Check(Math.Abs(Effective(legacyBias,cap,optic,opticNearest)-OracleDelta(Projection(.35f,1800f,true,false,6.5f,9f),opticNearest,cap))<1E-9,"optic-like bias uses optic projection rather than FPS coefficients");
void Fallback(Vector4 p,float nearest,float metres,string why)=>Check(Bits(Effective(legacyBias,metres,p,nearest))==Bits(legacyBias),"invalid conversion preserves legacy bias: "+why);
foreach(float bad in new[]{float.NaN,float.PositiveInfinity,float.NegativeInfinity})
{
    for(int component=0;component<4;component++){var p=fps;p[component]=bad;Fallback(p,.5f,cap,"nonfinite projection coefficient "+component);}
    Fallback(fps,bad,cap,"nonfinite nearest");
}
Fallback(Vector4.zero,Project(fps,250f),cap,"unsupported xy-dependent/oblique projection zero-coefficient sentinel");
Fallback(new Vector4(1f,1f,1f,0f),1f,cap,"zero inverse denominator");
Fallback(new Vector4(-float.MaxValue,1f,float.MaxValue,0f),2f,cap,"overflowing inverse denominator");
Fallback(new Vector4(0f,float.MaxValue,1f,-float.MaxValue),2f,cap,"nonfinite recovered depth");
Fallback(new Vector4(1f,0f,1f,0f),0f,cap,"zero recovered depth");
Fallback(new Vector4(0f,-1f,1f,0f),1f,cap,"negative recovered depth");
Fallback(new Vector4(0f,float.MaxValue,1f,0f),1f,float.MaxValue,"overflowing capped depth");
Fallback(fps,Project(fps,250f),float.Epsilon,"cap below float depth resolution");
Fallback(new Vector4(1f,-1f,1f,-1f),0f,cap,"zero original clip w");
Fallback(new Vector4(0f,1f,-1f,0f),-1f,cap,"negative original clip w");
Fallback(new Vector4(0f,1f,-1f,2f),1f,2f,"nonpositive capped clip w");
Fallback(new Vector4(-1f,1f,float.MaxValue,float.MaxValue),0f,cap,"overflowing original clip w");
Fallback(new Vector4(0f,float.MaxValue,float.MaxValue,0f),1f,1f,"overflowing capped clip w");
Fallback(new Vector4(float.MaxValue,-float.MaxValue,1f,2f),0f,cap,"nonfinite determinant/delta");
Fallback(new Vector4(0f,float.Epsilon,1f,0f),float.Epsilon,cap,"delta underflows to zero");
var result="DEPTH_BIAS_CPU_PASS checks="+checks+"; forward/reversed finite/infinite and optic-like projection oracle, metric cap distance cases, near-field invariance, disabled bit/packed compatibility, strict comparisons and invalid conversion fallback. Synchronous CPU reference only; no runtime, packaged shader, GPU/FMA, render or visual acceptance.";
System.IO.File.WriteAllText("@@OUT@@/depth-bias-cpu.txt",result);return result;
