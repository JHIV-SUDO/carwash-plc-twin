Shader "CarWashTwin/WashCoat"
{
    Properties
    {
        _Color ("Paint", Color) = (.5,.58,.68,1)
        _Metallic ("Metallic",Range(0,1))=.5
        _Glossiness ("Smoothness",Range(0,1))=.65
        _EmissionColor ("Glow",Color)=(0,0,0,0)
        _Splash ("Retention", Range(0,1))=1
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        CGPROGRAM
        #pragma surface surf Standard fullforwardshadows
        #pragma target 3.0
        sampler2D _WashFilm, _WashCells;
        half4 _Color,_EmissionColor;
        half _Metallic, _Glossiness, _Splash;
        float _WashCarX;
        struct Input { float3 worldPos; float3 worldNormal; };
        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            float3 p=IN.worldPos;
            p.x=_WashCarX-p.x+1.03;
            half3 film=tex2D(_WashFilm,float2(((p.x+1.45)*(255.0/4.96)+.5)/256.0,.5)).rgb;
            half wet=film.g, soap=film.r, clean=film.b;
            half3 base=_Color.rgb*lerp(.94h,1.06h,clean);
            half bead=0, layer=0, grain=0;
            if(soap+wet>.002h)
            {
                // Signed projection keeps the two sides of the body independent.
                float2 uv=float2(p.x+.61*p.z+.14*p.y,.89*p.z-1.13*p.y-.30*p.x);
                half4 flake=tex2D(_WashCells,uv*float2(1.71,1.38)+.36);
                half4 broad=tex2D(_WashCells,uv*float2(.88,.79)+flake.ba*.075);
                half4 small=tex2D(_WashCells,uv*float2(2.75,2.38)+broad.ba*.021);
                half4 fine=tex2D(_WashCells,uv*float2(6.4,5.8)+small.ba*.024);
                float2 streakUV=float2((p.x+p.z*.72)*2.5,(p.z*.24-p.y)*.41)+broad.ra*.009;
                half4 run=tex2D(_WashCells,streakUV+float2(0,-frac(_Time.y*.063)));
                half side=1-smoothstep(.28h,.91h,abs(IN.worldNormal.y));
                half capillary=(1-smoothstep(.14h,.31h,run.r))*side;
                half pearl=(1-smoothstep(.15h,.36h,small.r))*smoothstep(.29h,.68h,broad.r);
                bead=saturate(capillary*.65h+pearl)*wet;
                half thickness=soap*_Splash*(.76h+.23h*smoothstep(.15h,1.04h,p.y));
                half breakup=.132h+.088h*broad.r+.116h*small.r+.072h*fine.r+.065h*flake.g+.094h*run.r*side;
                half full=smoothstep(breakup-.25h,breakup+.37h,thickness+soap*capillary*.124h);
                layer=saturate((.12h*thickness+.79h*full)*saturate(soap*6.5h)*saturate(_Splash*1.5h));
                grain=(fine.r-.5h)*.055h+(small.g-.75h)*.049h+(broad.g-.7h)*.049h+(run.g-.75h)*.038h*side;
                base=base*lerp(1,.72h,wet)+bead*(.010h+.025h*small.b);
            }
            half3 suds=half3(.435,.485,.513)+grain;
            o.Albedo=lerp(base,suds,layer);
            o.Emission=_EmissionColor.rgb*(1-layer*.73h);
            o.Metallic=lerp(_Metallic,.009h,layer);
            o.Smoothness=lerp(lerp(_Glossiness,.87h,wet*.75h)+.064h*bead,.38h+grain,layer);
            o.Occlusion=1.0h;
            o.Alpha=1.0h;
        }
        ENDCG
    }
    Fallback "Standard"
}
