Shader "CarWashTwin/WashJet"
{
    Properties
    {
        _FlowTime ("Flow seconds", Float) = 0
        _Water ("Water opacity", Range(0,2)) = 1
        _Foam ("Foam opacity", Range(0,2)) = 1
        _Air ("Air opacity", Range(0,2)) = 1
    }
    SubShader
    {
        Tags { "Queue"="Transparent+65" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float _FlowTime, _Water, _Foam, _Air;

            struct Input
            {
                float4 vertex : POSITION;
                float4 flow : TEXCOORD0;
                float2 layer : TEXCOORD1;
            };
            struct Varyings
            {
                float4 pos : SV_POSITION;
                float4 flow : TEXCOORD0;
                float2 layer : TEXCOORD1;
            };
            Varyings vert(Input v)
            {
                Varyings o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.flow = v.flow;
                o.layer = v.layer;
                return o;
            }

            float hash21(float2 p)
            {
                float3 q = frac(p.xyx * float3(.1031, .1030, .0973));
                q += dot(q, q.yzx + 33.33);
                return frac((q.x + q.y) * q.z);
            }
            float noise2(float2 p)
            {
                float2 c = floor(p);
                float2 f = frac(p);
                f = f*f*(3.0 - 2.0*f);
                return lerp(lerp(hash21(c), hash21(c+float2(1,0)), f.x),
                            lerp(hash21(c+float2(0,1)), hash21(c+1), f.x), f.y);
            }

            half4 frag(Varyings i) : SV_Target
            {
                // Interpolate the physical span first. Interpolating an angular
                // coordinate directly produces a diagonal seam across each fan.
                float u = i.flow.x / max(.001, i.flow.y);
                float d = i.flow.z;
                float along = i.flow.w;
                float kind = i.layer.x;
                float seed = i.layer.y;
                if (kind > 2.5)
                {
                    float w=saturate(kind-3.);
                    float t=along*2.8-_FlowTime*9.4+seed*59.;
                    float cloud=noise2(float2(t,u*2.6+seed));
                    float wisps=noise2(float2(.54*t+seed*1.4,u*7.7+cloud));
                    float edges=1-smoothstep(.16,.94,abs(u)+.35*(cloud-.5));
                    float envelope=smoothstep(.0,.13,along)*(1-smoothstep(.30,1.,along));
                    float a=edges*envelope*(.08+.18*cloud+.24*wisps)*(.52+.48*w);
                    return half4(.60,.832,.955,saturate(a*_Air));
                }
                if (kind > 1.5)
                {
                    // Sparse moving glints inside the slot, taper at impact.
                    float phase = frac(d*1.32 - _FlowTime*(5.5+.8*frac(seed)) + seed);
                    float pulse = smoothstep(.04,.59,phase)*(1.0-smoothstep(.63,.77,phase));
                    float edge = saturate(1-u*u);
                    float alpha = (.067+.235*pulse) * edge *
                                  (1.0-smoothstep(.73,.99,along));
                    return half4(.47,.81,.96,saturate(alpha*_Air));
                }

                float fade = 1.0-smoothstep(.32,1.0,abs(u));
                float root = 1.0-smoothstep(.025,.43,d);
                if (kind > .5)
                {
                    float2 p = float2(i.flow.x*29 + seed, (d - 3.85*_FlowTime)*9);
                    float clump = noise2(p);
                    float froth = noise2(p*2.61 + 4.1);
                    float rim = 1.0-smoothstep(.53,.99,abs(u)+.23*(clump-.5));
                    float a = rim*(.38+.28*clump+.16*froth+.15*root);
                    half3 col = lerp(half3(.50,.63,.71),half3(.82,.88,.91),.52*clump+.48*froth);
                    return half4(col, saturate(a*_Foam*(1-.35*smoothstep(1.33,2.37,d))));
                }

                // Water separates into fine, longitudinal filaments. Integrate
                // subpixel striations into the clear carrier at overview scale.
                float advect = d - 7.9*_FlowTime;
                float2 p = float2(u*10.0+seed, advect*2.35);
                float grain = noise2(p);
                float streak = noise2(float2(p.x*1.87, p.y*.33 + seed));
                float resolved = 1.0-smoothstep(.035,.16,fwidth(u));
                float glint = lerp(.23,smoothstep(.52,.89,streak+.29*(grain-.5)),resolved);
                float alpha = fade * (.062+.099*grain+.205*glint+.24*root);
                alpha *= (1.0-.65*smoothstep(1.4,2.4,d))*(1.0-.34*smoothstep(.68,1.0,along));
                half3 water = lerp(half3(.32,.66,.84),half3(.87,.95,1.0),glint);
                return half4(water, saturate(alpha*_Water));
            }
            ENDCG
        }
    }
    Fallback Off
}
