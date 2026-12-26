Shader "CarWashTwin/WashCloth"
{
    Properties
    {
        _Color ("Foam rubber", Color) = (1,1,1,1)
        _Glossiness ("Smoothness", Range(0,1)) = 0.39
        [HideInInspector] _Side ("Vertical roller", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma target 3.0
        #pragma surface surf Standard vertex:bend addshadow fullforwardshadows

        sampler2D _WashEnvelope;
        float _WashCarX, _Side;
        half4 _Color;
        half _Glossiness;
        struct Input { float3 worldNormal; float3 worldPos; };

        float reachAt(float x, float t)
        {
            float2 uv = (float2((x + 1.45) * (372.0 / 4.96), t * 120.0) + 0.5) / float2(373.0, 121.0);
            float2 shell = tex2Dlod(_WashEnvelope, float4(uv, 0, 0)).rg;
            if (_Side < 0.5) return shell.r;

            // A fork spans up to 70 mm axially. Bridge the sharp silhouette of
            // the 142 mm mirror pod so the triangles between fingers clear it too.
            float2 d = abs(float2(x, t * 1.60) - float2(0.270, 0.966));
            float2 skirt = smoothstep(float2(0.104, 0.078), float2(0.200, 0.153), d);
            float pod = 1.071 - dot(skirt, float2(0.24, 0.24));
            return max(shell.g, pod);
        }

        void bend(inout appdata_full v)
        {
            float3 p = mul(unity_ObjectToWorld, v.vertex).xyz;
            float x = _WashCarX - p.x + 1.03;
            float t = lerp(abs(p.z) / 1.20, p.y / 1.60, _Side);
            float q = lerp(p.y, abs(p.z), _Side);
            float compression = max(0.0, reachAt(x, t) + 0.003 - q);
            if (compression > 0.0)
            {
                // Strips trail the rotation. Reproject at the displaced tip,
                // retaining a small fraction of the original two-skin thickness.
                float drag = lerp(0.65, -0.54, _Side) * compression;
                float shell = reachAt(x - drag, t);
                float push = max(0.0, shell + 0.003 - q) * 0.985;
                p.x += drag;
                p.y += push * (1.0 - _Side);
                p.z += push * _Side * sign(p.z);
                v.vertex = mul(unity_WorldToObject, float4(p, 1.0));
            }
        }

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            half nv = saturate(abs(dot(normalize(IN.worldNormal), normalize(UnityWorldSpaceViewDir(IN.worldPos)))));
            half rim = (1.0h - nv) * (1.0h - nv);
            o.Albedo = _Color.rgb * (1.0h + 0.16h * rim);
            o.Metallic = 0;
            o.Smoothness = _Glossiness;
            o.Alpha = 1;
        }
        ENDCG
    }
    FallBack "Diffuse"
}
