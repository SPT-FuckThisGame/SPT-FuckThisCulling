using System;
using UnityEngine;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityEngine
    {
        // The existing shader expands its raster footprint by two full-resolution
        // pixels. Use a stable footprint only when jitter is within one pixel and
        // all other projection terms match, retaining coverage of jittered depth.
        internal static Matrix4x4 StableQueryProjection(Matrix4x4 rendered,Matrix4x4 stable,int width,int height)
        {
            if(width<=0||height<=0)return rendered;
            for(int i=0;i<16;i++)
            {
                if(float.IsNaN(stable[i])||float.IsInfinity(stable[i])||float.IsNaN(rendered[i])||float.IsInfinity(rendered[i]))return rendered;
                if(i!=8&&i!=9&&Math.Abs(rendered[i]-stable[i])>1e-5f)return rendered;
            }
            if(Math.Abs(rendered.m02-stable.m02)*width*.5f>1f||Math.Abs(rendered.m12-stable.m12)*height*.5f>1f)return rendered;
            // Never substitute depth/perspective terms, even within the tolerance.
            // Only cancel the subpixel x/y jitter covered by the raster guard.
            rendered.m02=stable.m02;rendered.m12=stable.m12;return rendered;
        }
    }
}
