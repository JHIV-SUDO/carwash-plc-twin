Shader "CarWashTwin/WashContact"
{
    SubShader
    {
        Tags { "Queue"="Transparent-60" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            ZWrite Off Cull Off
            Offset -1, -1
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct v2f {float4 pos:SV_POSITION; half3 uv:TEXCOORD0;};
            v2f vert(float4 p:POSITION,float3 uv:TEXCOORD0) {
                v2f o; o.pos=UnityObjectToClipPos(p);o.uv=uv;return o;
            }
            half4 frag(v2f i):SV_Target {
                half2 r=i.uv.xy*i.uv.xy;
                half d=saturate(1-dot(r,r));
                return half4(.006,.011,.015,i.uv.z*d*d);
            }
            ENDCG
        }
    }
}
