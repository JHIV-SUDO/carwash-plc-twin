Shader "CarWashTwin/Courtyard"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct v2f {float4 pos:SV_POSITION;float3 world:TEXCOORD0;};
            v2f vert(float4 p:POSITION) {
                v2f o; o.pos=UnityObjectToClipPos(p);
                o.world=mul(unity_ObjectToWorld,p).xyz; return o;
            }
            // The two distant service walls are already in the scene.
            // Analytic seams and glazing require neither texture maps nor extra geometry.
            half4 frag(v2f i):SV_Target {
                float z=i.world.z+.45;
                float h=i.world.y;
                float dx=max(.001,fwidth(z)),dy=max(.001,fwidth(h));
                float bay=abs(frac(z*.5+.5)-.5)*2;
                float rib=abs(frac(z*4+.5)-.5)*.25;
                float band=abs(h-2.24);
                half3 trim=half3(.100,.126,.146);
                half3 wall=half3(.258,.296,.316);
                wall*=.70+.30*smoothstep(.03,2.32,h);
                wall*=1-.071*(1-smoothstep(.006,.008+dx,rib));
                half3 glass=lerp(half3(.183,.259,.317),half3(.389,.476,.524),saturate((h-1.68)*.94));
                glass+=.034*smoothstep(.21,.59,sin(h*10+z*.33));
                half window=1-smoothstep(.548,.548+dy,band);
                half3 c=lerp(wall,glass,window);
                float edge=min(abs(band-.55),bay);
                c=lerp(trim,c,smoothstep(.024,.024+max(dx,dy),edge));
                c=lerp(trim*.67,c,smoothstep(.234,.245+dy,h));
                c*=.54+.46*smoothstep(0,.14,h);
                return half4(c,1);
            }
            ENDCG
        }
    }
    Fallback "Unlit/Color"
}
