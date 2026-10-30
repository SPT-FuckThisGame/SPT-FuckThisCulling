using UnityEngine;

namespace FuckThisCulling
{

    internal sealed partial class VisibilityEngine
    {
        bool tinyViewValid;
        Vector3 tinyPosition;Quaternion tinyRotation;Matrix4x4 tinyProjection;
        internal long TinyHoleViewResets;
        internal int TinyHoleHeldVisible=>deltaCache?.TinyHoleHeldVisible??0;
        void PrepareTinyHoleStability(bool visibleDebug)
        {
            bool enabled=host.Mode==TestMode.D&&detailMode>=2&&!visibleDebug&&(host.StabilizeTinyHoles?.Value??true);
            deltaCache.SetTinyHoleFiltering(enabled);
            if(!enabled||retained==null){tinyViewValid=false;return;}
            bool valid=true;
            for(int i=0;i<16;i++)valid&=Finite(retained.queryProjection[i]);
            valid&=Finite(retained.position.x)&&Finite(retained.position.y)&&Finite(retained.position.z)
                &&Finite(retained.rotation.x)&&Finite(retained.rotation.y)&&Finite(retained.rotation.z)&&Finite(retained.rotation.w);
            if(!valid){deltaCache.ResetTinyHoleHistory();tinyViewValid=false;return;}
            bool changed=!tinyViewValid||(retained.position-tinyPosition).sqrMagnitude>.000025f||Quaternion.Angle(retained.rotation,tinyRotation)>.03f;
            if(!changed)for(int i=0;i<16;i++)if(System.Math.Abs(retained.queryProjection[i]-tinyProjection[i])>1e-5f){changed=true;break;}
            if(changed)
            {
                deltaCache.ResetTinyHoleHistory();if(tinyViewValid)TinyHoleViewResets++;
                tinyViewValid=true;tinyPosition=retained.position;tinyRotation=retained.rotation;tinyProjection=retained.queryProjection;
            }
        }
    }
}
