using UnityEngine;
using System;
using System.Collections.Generic;
using Object=UnityEngine.Object;

namespace CarWashTwin
{
    // Measurements are in metres. The two channels are downward and lateral
    // ray hits against the bodywork, wheels, trim and mirrors of this sedan.
    internal sealed class CarWashSurface : IDisposable
    {
        const int Width=373, Rows=121, Samples=256;
        const float MinX=-1.45f, Span=4.96f;
        readonly Color[] profile;
        readonly Color32[] coat=new Color32[Samples];
        readonly float[] foam=new float[Samples], wet=new float[Samples];
        readonly Texture2D envelope, film, bubbles;
        readonly Dictionary<Material,Material> painted=new Dictionary<Material,Material>();
        readonly Shader shader;
        float carX=-1.03f;
        int last=-1;
        float prevGantry;
        bool dirty=true;

        public CarWashSurface(CarWashVisualRig r)
        {
            var bytes=Resources.Load<TextAsset>("SedanEnvelope");
            if(!bytes||bytes.bytes.Length!=Width*Rows*4)throw new InvalidOperationException("Sedan profile mismatch.");
            envelope=new Texture2D(Width,Rows,TextureFormat.RGHalf,false,true){name="Body dimensions",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            envelope.LoadRawTextureData(bytes.bytes);
            profile=envelope.GetPixels();
            envelope.Apply(false,true);
            Shader.SetGlobalTexture("_WashEnvelope",envelope);
            film=new Texture2D(Samples,1,TextureFormat.RGBA32,false,true){name="Surface state",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            Shader.SetGlobalTexture("_WashFilm",film);
            bubbles=Microstructure();
            Shader.SetGlobalTexture("_WashCells",bubbles);
            shader=Resources.Load<Shader>("WashCoat");
            if(!shader||!shader.isSupported)throw new InvalidOperationException("Missing vehicle finish shader");
            Paint(r.carBodyRenderer,false);
            foreach(var w in r.carWheels)Paint(w.GetComponent<Renderer>(),true);
            SetCarX(r.carRoot.position.x);
        }

        static Texture2D Microstructure()
        {
            const int side=256, count=22;
            var tex=new Texture2D(side,side,TextureFormat.RGBA32,true,true){name="Soap cells",filterMode=FilterMode.Trilinear,wrapMode=TextureWrapMode.Repeat};
            Color32[] px=new Color32[side*side];
            var seeds=new Vector2[count*count];
            var rng=new System.Random(4737);
            for(int i=0;i<seeds.Length;++i)
                seeds[i]=new Vector2(.08f+.84f*(float)rng.NextDouble(),.08f+.84f*(float)rng.NextDouble());
            for(int y=0;y<side;++y)for(int x=0;x<side;++x)
            {
                float u=x*(float)count/side,v=y*(float)count/side;
                int ix=(int)u,iy=(int)v;
                float d=3,d2=3;Vector2 dir=Vector2.zero;
                for(int i=ix-1;i<=ix+1;++i)for(int j=iy-1;j<=iy+1;++j)
                {
                    Vector2 seed=seeds[(j+count)%count*count+(i+count)%count];
                    Vector2 q=new Vector2(u-(i+seed.x),v-(j+seed.y));
                    float s=q.sqrMagnitude;
                    if(s<d){d2=d;d=s;dir=q;}else if(s<d2)d2=s;
                }
                float a=Mathf.Sqrt(d);
                px[y*side+x]=new Color(Mathf.Clamp01(a*1.45f),Mathf.Clamp01((Mathf.Sqrt(d2)-a)*8f),.5f+.52f*dir.x,.5f+.52f*dir.y);
            }
            tex.SetPixels32(px);tex.Apply(true,true);return tex;
        }
        void Paint(Renderer r,bool wheel)
        {
            var mats=r.sharedMaterials;
            for(int i=0;i<mats.Length;i++)
            {
                var src=mats[i]; if(!src)continue;
                var n=src.name;
                if(n.Contains("fabric")||n.Contains("Caliper")||n.Contains("BrakeRotor"))continue;
                if(!painted.TryGetValue(src,out var m))
                {
                    m=new Material(shader){name=n+" (wet finish)"};
                    m.color=src.color;
                    m.SetFloat("_Glossiness",src.GetFloat("_Glossiness"));
                    m.SetFloat("_Metallic",src.GetFloat("_Metallic"));
                    m.SetColor("_EmissionColor",src.GetColor("_EmissionColor"));
                    // Paint keeps a denser film than glass, lamp lenses or rubber.
                    float keep = n == "CarPaintPro" ? 1f :
                        n.Contains("Glass") ? .63f :
                        n.Contains("Smoked") || n.Contains("Ruby") || n.Contains("Optics") || n.Contains("Drl") ? .33f :
                        n.Contains("Tire") ? .185f :
                        n.Contains("Alloy") || n.Contains("Chrome") ? .38f : .46f;
                    m.SetFloat("_Splash",wheel ? Mathf.Min(keep,.32f) : keep);
                    painted.Add(src,m);
                }
                mats[i]=m;
            }
            r.sharedMaterials=mats;
        }
        public void SetCarX(float pos)
        {
            carX=pos;
            Shader.SetGlobalFloat("_WashCarX",pos);
        }
        float Sample(float worldX,float t,bool width)
        {
            float a=(carX+1.03f-worldX-MinX)*((Width-1)/Span);
            if(a<0||a>=Width-1||t<0||t>=1)return 0;
            float b=t*(Rows-1);
            int i=(int)a,j=(int)b,n=j*Width+i; a-=i;b-=j;
            if(width)return (profile[n].g*(1-a)+profile[n+1].g*a)*(1-b)+(profile[n+Width].g*(1-a)+profile[n+Width+1].g*a)*b;
            return (profile[n].r*(1-a)+profile[n+1].r*a)*(1-b)+(profile[n+Width].r*(1-a)+profile[n+Width+1].r*a)*b;
        }
        public float Height(float worldX,float worldZ)=>Sample(worldX,Mathf.Abs(worldZ)/1.2f,false);
        public float HalfWidth(float worldX,float worldY)=>Sample(worldX,worldY/1.60f,true);
        static float Ramp(float x){x=Mathf.Clamp01(x);return x*x*(3-2*x);}
        static byte Byte(float x)=>(byte)(Mathf.Clamp01(x)*255+.5f);
        public void Apply(CarWashSnapshot s,float gx,float dt)
        {
            int step=(int)s.Step;
            bool enter=last!=step;
            bool preview=(last<=0&&step>=2)||Mathf.Abs(gx-prevGantry)>.5f;
            float travel=preview?0f:Mathf.Min(.16f,Mathf.Abs(gx-prevGantry));
            last=step;prevGantry=gx;
            if(!s.DI_CarPresent||step==12||(!s.Auto_Run&&step==0&&!s.Fault_Latch&&s.CarWetness<.01f&&s.CarFoam<.01f))
            {
                if(!dirty)return;
                Array.Clear(foam,0,Samples);Array.Clear(wet,0,Samples);Array.Clear(coat,0,Samples);
                dirty=false;
            }
            else if(s.Fault_Latch||!s.Safety_OK||!s.Auto_Run)return;
            else
            {
                dirty=true;
                for(int i=0;i<Samples;i++)
                {
                    float x=carX+1.03f-MinX-i*(Span/(Samples-1));
                    float water=gx-.60f, soap=gx+.655f, tip=gx-.30f, side=gx+.33f;
                    if(preview && enter){foam[i]=step>=4?s.CarFoam:0;wet[i]=s.CarWetness;}
                    if(s.DO_WaterPump)
                    {
                        float reach=step==1?Ramp((x-water+.24f)/.38f):Ramp((water-x+.28f)/.43f);
                        wet[i]=Mathf.Max(wet[i],reach);foam[i]=Mathf.MoveTowards(foam[i],0,dt*reach*3);
                    }
                    if(s.DO_DetSpray)
                    {
                        float reach=step==3?Ramp((x-soap+.46f)/.48f):Ramp((soap-x+.64f)/.50f);
                        if(step==4)reach=Mathf.Max(reach,Ramp((x+3.54f)/.53f));
                        foam[i]=Mathf.Max(foam[i],reach*(.90f+.10f*s.CarFoam));
                        wet[i]=Mathf.Max(wet[i],.86f);
                    }
                    if(step>=5&&step<=8)
                    {
                        // The parked strips wipe only where they pass. Powered dwell
                        // works locally, without rescaling untouched foam on the whole car.
                        float top=Ramp((.47f-Mathf.Abs(x-tip))/.35f);
                        float flank=Ramp((.41f-Mathf.Abs(x-side))/.30f);
                        float touch=Mathf.Max(top,flank);
                        if(s.DO_BrushRun)
                            foam[i]=Mathf.MoveTowards(foam[i],0f,touch*dt*.54f);
                        else
                            foam[i]*=1f-Mathf.Min(.32f,travel*(top*.51f+flank*.54f));
                        wet[i]=Mathf.Max(wet[i],s.CarWetness);
                    }
                    if(s.DO_BlowerRun)
                    {
                        float strike=gx-.475f-.404f*(2.455f-Height(x,0));
                        float swept=step==9?Ramp((x-strike+.14f)/.24f):Ramp((strike-x+.17f)/.26f);
                        if(s.DryCycleCount>0)swept=1;
                        foam[i]=Mathf.MoveTowards(foam[i],0,dt*(.025f+2.25f*swept));
                        wet[i]=Mathf.MoveTowards(wet[i],0,dt*(.005f+2.85f*swept));
                    }
                    coat[i]=new Color32(Byte(foam[i]),Byte(wet[i]),Byte(s.CarCleanliness),255);
                }
            }
            film.SetPixels32(coat);film.Apply(false,false);
        }
        public void Dispose()
        {
            foreach(var m in painted.Values)Object.Destroy(m);
            Object.Destroy(envelope);Object.Destroy(film);Object.Destroy(bubbles);
        }
    }
}
