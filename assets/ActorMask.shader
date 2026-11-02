// Actor mask: writes 1 where EFT's AmbientHighlight.StencilType bits 0-1 (Characters=1, Hands=2) are set in the bound depth-stencil, 0 elsewhere.
// Same stencil block and fragment as FuckTheseFX's Hidden/FuckTheseFX/Occlusion pass 3 (ActorStencil); only the vertex stage differs:
// a SV_VertexID fullscreen triangle (DrawProcedural) replaces its quad mesh, so no mesh asset is needed. Coverage and rasterization rules are identical.
Shader "Hidden/FuckThisCulling/ActorMask"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            Name "ActorStencil"
            Stencil { Ref 0 ReadMask 3 WriteMask 0 Comp NotEqual Pass Keep Fail Keep ZFail Keep }
            HLSLPROGRAM
            #pragma target 4.5
            #pragma only_renderers d3d11
            #pragma vertex Vert
            #pragma fragment Mask
            float4 Vert(uint id:SV_VertexID):SV_POSITION
            {
                float2 corner=float2((id<<1)&2,id&2);
                return float4(corner*2-1,0,1);
            }
            float4 Mask():SV_Target { return 1; }
            ENDHLSL
        }
    }
    Fallback Off
}
