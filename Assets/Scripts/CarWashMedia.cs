using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace CarWashTwin
{
    /// <summary>Pressure sheets and secondary spray. All distances are in world metres.</summary>
    internal sealed class CarWashMedia : System.IDisposable
    {
        readonly CarWashVisualRig rig;
        readonly CarWashSurface surface;
        readonly GameObject jets;
        readonly Mesh mesh;
        readonly MeshRenderer renderer;
        readonly Material material;
        readonly List<Vector3> vertices = new List<Vector3>(640);
        readonly List<Vector4> flow = new List<Vector4>(640);
        readonly List<Vector2> layers = new List<Vector2>(640);
        readonly List<int> indices = new List<int>(1800);
        readonly ParticleSystem[] systems;
        static readonly int FlowTime = Shader.PropertyToID("_FlowTime");
        static readonly Vector3 Knife = new Vector3(-.374607f, -.927184f, 0);
        static readonly Color Water = new Color(.79f,.94f,1,.78f);
        static readonly Color Suds = new Color(.88f,.934f,.964f,.80f);
        static readonly Color Mist = new Color(.86f,.945f,1,.29f);

        // One cross-section per nozzle, reused for both the mesh and its droplets.
        const int Segments = 10;
        struct Stream
        {
            public Vector3 start, end;
            public bool onCar;
        }
        readonly Stream[] rays = new Stream[Segments+1];
        uint state = 0x7892b2a3u;
        float clock, dt, previousX, travelSpeed;
        bool active, hasCar;
        Matrix4x4 toLocal;

        internal CarWashMedia(CarWashVisualRig rig, CarWashSurface surface)
        {
            this.rig = rig;
            this.surface = surface;
            if (rig.waterCurtainRenderer) rig.waterCurtainRenderer.enabled = false;
            if (rig.foamCurtainRenderer) rig.foamCurtainRenderer.enabled = false;
            if (rig.airCurtainRenderer) rig.airCurtainRenderer.enabled = false;

            jets = new GameObject("Nozzle sheets") { layer = rig.gameObject.layer };
            jets.transform.SetParent(rig.transform, false);
            mesh = new Mesh { name = "Moving spray fans" };
            mesh.MarkDynamic();
            jets.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = jets.AddComponent<MeshRenderer>();
            renderer.enabled = false;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            Shader shader = Resources.Load<Shader>("WashJet");
            if (shader != null && shader.isSupported)
            {
                material = new Material(shader) { name = "Spray and air" };
                renderer.sharedMaterial = material;
            }
            else Debug.LogError("Missing or unsupported Resources/WashJet.shader", rig);

            systems = new[] {
                rig.psWaterTop, rig.psWaterSideFront, rig.psWaterSideRear, rig.psWaterAtomizedMist,
                rig.psWaterSplash, rig.psCarWaterDrip, rig.psFoamSpray, rig.psFoamAerosol,
                rig.psCarFoamCling, rig.psBrushMist, rig.psBrushDroplets,
                rig.psAirKnife, rig.psAirBlowOffMist
            };
            Configure(rig.psWaterTop, 0, .009f);
            Configure(rig.psWaterSideFront, 0, .008f);
            Configure(rig.psWaterSideRear, 0, .008f);
            Configure(rig.psWaterAtomizedMist, .08f);
            Configure(rig.psWaterSplash, 1, .006f);
            Configure(rig.psCarWaterDrip, 1, .009f);
            Configure(rig.psFoamSpray, 0);
            Configure(rig.psFoamAerosol, .14f);
            Configure(rig.psCarFoamCling, .06f);
            Configure(rig.psBrushMist, .22f);
            Configure(rig.psBrushDroplets, 1, .005f);
            Configure(rig.psAirKnife, 0, .013f);
            Configure(rig.psAirBlowOffMist, .82f, .009f);
            if (rig.psAirBlowOffMist && rig.psWaterSplash)
                rig.psAirBlowOffMist.GetComponent<ParticleSystemRenderer>().sharedMaterial =
                    rig.psWaterSplash.GetComponent<ParticleSystemRenderer>().sharedMaterial;
        }

        static void Configure(ParticleSystem ps, float gravity, float stretch = 0)
        {
            if (!ps) return;
            ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Shape;
            main.simulationSpeed = 1;
            main.useUnscaledTime = true;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            main.maxParticles = 512;
            main.startLifetime = .2f;
            main.startSpeed = 0;
            main.startSize = .02f;
            main.startRotation = 0;
            main.startColor = Color.white;
            main.gravityModifier = gravity;
            var emission = ps.emission;
            emission.rateOverTime = 0;
            emission.rateOverDistance = 0;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;
            var noise = ps.noise;
            noise.enabled = false;
            var size = ps.sizeOverLifetime;
            size.enabled = false;
            var color = ps.colorOverLifetime;
            var fade = new Gradient();
            fade.SetKeys(new[] { new GradientColorKey(Color.white,0), new GradientColorKey(Color.white,1) },
                         new[] { new GradientAlphaKey(.72f,0), new GradientAlphaKey(1,.14f),
                                 new GradientAlphaKey(.86f,.61f), new GradientAlphaKey(0,1) });
            color.color = fade;
            color.enabled = true;
            var pr = ps.GetComponent<ParticleSystemRenderer>();
            pr.renderMode = stretch > 0 ? ParticleSystemRenderMode.Stretch : ParticleSystemRenderMode.Billboard;
            pr.lengthScale = 1.12f;
            pr.velocityScale = stretch;
            pr.cameraVelocityScale = 0;
            pr.shadowCastingMode = ShadowCastingMode.Off;
            pr.receiveShadows = false;
        }

        internal void Apply(CarWashSnapshot s, float dt)
        {
            bool running = s.DO_WaterPump || s.DO_DetSpray || s.DO_BlowerRun || s.DO_BrushRun;
            if (!s.Safety_OK || !s.DI_EStop_NC || s.Fault_Latch || s.Homing_Active || !running || !rig.gantryRoot)
            {
                if (active) Stop();
                return;
            }

            this.dt = Mathf.Clamp(dt, 0, .08f);
            clock += this.dt;
            hasCar = s.DI_CarPresent;
            float gx = rig.gantryRoot.position.x;
            // Only free-flight particles inherit carriage velocity. Rebounds,
            // clinging suds and drips stay in the frame of the struck surface.
            travelSpeed = active && this.dt > .0001f ? Mathf.Clamp((gx-previousX)/this.dt,-3.2f,3.2f) : 0;
            previousX = gx;
            active = true;
            toLocal = jets.transform.worldToLocalMatrix;
            vertices.Clear();
            flow.Clear();
            layers.Clear();
            indices.Clear();
            if (s.DO_WaterPump)
            {
                for (int k=-4; k<=4; ++k)
                    Fan(new Vector3(gx-.60f,2.490f,k*.28f), 0, false, k+4);
                for (int sign=-1; sign<=1; sign+=2)
                    for (int k=0; k<3; ++k)
                        Fan(new Vector3(gx-.60f,.925f+k*.45f,sign*1.31f), sign, false, 9+k+(sign>0?3:0));
            }
            if (s.DO_DetSpray)
                for (int k=-3; k<=3; ++k)
                    Fan(new Vector3(gx+.655f,2.490f,k*.34f), 0, true, k+3);
            if (s.DO_BlowerRun) Air(gx, Mathf.Clamp01(Mathf.Max(s.CarWetness,s.CarFoam)));
            if (s.DO_BrushRun && (s.DO_WaterPump || s.CarWetness > .005f || s.CarFoam > .005f))
            {
                float factor = s.DO_WaterPump ? .57f : 1;
                Brush(rig.topBrushRotor, 0, factor, s.CarFoam);
                Brush(rig.sideBrushFront, 1, factor, s.CarFoam);
                Brush(rig.sideBrushRear, -1, factor, s.CarFoam);
            }
            renderer.enabled = vertices.Count > 0 && material != null;
            if (!renderer.enabled) return;
            material.SetFloat(FlowTime, clock);
            mesh.Clear(false);
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, flow);
            mesh.SetUVs(1, layers);
            mesh.SetTriangles(indices, 0, true);
        }

        void Stop()
        {
            active = false;
            if (renderer) renderer.enabled = false;
            foreach (ParticleSystem ps in systems)
                if (ps) ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        public void Dispose()
        {
            Stop();
            if (jets) Object.Destroy(jets);
            if (material) Object.Destroy(material);
            if (mesh) Object.Destroy(mesh);
        }

        // Find the first intersection, including an inclined knife crossing the
        // windscreen. Unobstructed opposed side fans meet at the centre plane.
        Stream Trace(Vector3 origin, Vector3 direction, float limit, int side)
        {
            Stream ray = new Stream {start=origin, end=origin+direction*limit};
            if (!hasCar) return ray;
            int steps = side != 0 ? 10 : direction.x < -.3f ? 14 : 7;
            float lo = 0;
            for (int j=1; j<=steps; ++j)
            {
                float hi = (j == steps) ? limit : limit*j/steps;
                if (Inside(origin+direction*hi, side))
                {
                    for (int b=0; b<6; ++b)
                    {
                        float mid = (lo+hi)*.5f;
                        if (Inside(origin+direction*mid,side)) hi = mid;
                        else lo = mid;
                    }
                    ray.end = origin+direction*lo;
                    ray.onCar = true;
                    break;
                }
                lo = hi;
            }
            return ray;
        }

        bool Inside(Vector3 p, int side)
        {
            if (side == 0)
            {
                float y = surface.Height(p.x,p.z);
                return y > .01f && p.y <= y;
            }
            float z = surface.HalfWidth(p.x,p.y);
            return z > .01f && side*p.z <= z;
        }

        void Vertex(Vector3 p, float u, float halfSpan, float distance, float along, Vector2 layer)
        {
            vertices.Add(toLocal.MultiplyPoint3x4(p));
            flow.Add(new Vector4(u*halfSpan,halfSpan,distance,along));
            layers.Add(layer);
        }

        void Quad()
        {
            int n = vertices.Count-4;
            indices.Add(n); indices.Add(n+1); indices.Add(n+2);
            indices.Add(n+2); indices.Add(n+1); indices.Add(n+3);
        }

        void Fan(Vector3 mouth, int side, bool foam, int id)
        {
            Vector3 axis = side == 0 ? Vector3.down : Vector3.back*side;
            Vector3 span = side == 0 ? Vector3.forward : Vector3.up;
            // The two upper banks aim down at the shoulders. Brass mouths stay
            // exactly on the FBX outlets. Off-car spray breaks up into a mist.
            float slope = side != 0 ? .174f : foam ? .196f : .148f;
            float aim = side == 0 ? 0f : mouth.y > 1.6f ? -.49f : mouth.y > 1.1f ? -.235f : -.085f;
            if(side == 0 && Mathf.Abs(mouth.z)>.84f)
                aim=-Mathf.Sign(mouth.z)*(foam?.126f:.143f);
            float range = side == 0 ? mouth.y-.008f : Mathf.Abs(mouth.z);
            Vector2 layer = new Vector2(foam ? 1 : 0, id*13.71f);
            for (int i=0; i<=Segments; ++i)
            {
                float u = 2f*i/Segments-1;
                // A shallow folded sheet has a visible edge in the side view.
                float curve = Mathf.Sin(4.4f*u+1.9f*id+.22f*Mathf.Sin(8*clock+id));
                float fold = foam ? .031f*curve : -.019f+.015f*curve;
                Vector3 start = mouth+span*(u*.008f);
                float spread = slope;
                // Keep the outside half of each end fan clear of the return pipes.
                if (side == 0 && mouth.z*u > 0)
                    spread = Mathf.Min(spread,(1.292f-Mathf.Abs(mouth.z))/range);
                Vector3 direction = axis+span*(aim+spread*u)+Vector3.right*fold;
                Stream ray = rays[i] = Trace(start, direction, range, side);
                float length = Vector3.Dot(ray.end-start,axis);
                Vertex(start,u,.008f,0,0,layer);
                Vertex(ray.end,u,.008f+spread*length,length,1,layer);
                // A car edge is a depth discontinuity. Connecting a roof impact
                // to a floor impact would create a vertical polygon through the car.
                if (i>0 && rays[i-1].onCar==ray.onCar &&
                    (rays[i-1].end-ray.end).sqrMagnitude<.16f) Quad();
            }
            ParticleSystem stream = foam ? rig.psFoamSpray :
                side == 0 ? rig.psWaterTop : side > 0 ? rig.psWaterSideFront : rig.psWaterSideRear;
            int n = Count(foam ? 110 : side == 0 ? 148 : 89);
            for (int i=0; i<n; ++i)
            {
                Stream ray = Sample();
                float speed = foam ? Range(3.7f,5.1f) : Range(8.5f,11.5f);
                float size = foam ? Range(.034f,.069f) : Range(.010f,.024f);
                Flight(stream,ray,speed,size,foam ? Suds : Water);
            }
            int impacts = Count(foam ? 41 : side == 0 ? 104 : 65);
            for (int i=0; i<impacts; ++i)
            {
                Stream ray = Sample();
                Vector3 p = ray.end;
                bool collision = side != 0 && !ray.onCar;
                Vector3 normal = collision ? Vector3.down : -axis;
                Vector3 v = normal*Range(.53f,2.35f)+span*Range(-1.46f,1.46f)+Vector3.right*Range(-1.33f,1.33f);
                if (foam)
                {
                    // Short-lived suds bloom on arrival. Persistent film belongs to the car.
                    Emit(rig.psCarFoamCling,p+normal*.011f,v*.13f,Range(.051f,.110f),Range(.14f,.32f),Suds);
                }
                else
                {
                    if (collision) v *= .61f;
                    float life = Range(.16f,.47f);
                    if (!ray.onCar && side == 0) life = Mathf.Min(life,v.y*.203f);
                    Emit(rig.psWaterSplash,p+normal*.006f,v,Range(.014f,.033f),life,Water);
                    if (side != 0 && ray.onCar && Next()<.40f) Drip(p.x,side);
                }
                if (Next() < (foam ? .30f : .52f))
                    Emit(foam ? rig.psFoamAerosol : rig.psWaterAtomizedMist,
                         p+normal*.022f,v*.34f,Range(.095f,.235f),Range(.13f,.29f),Mist);
            }
        }

        Stream Sample()
        {
            float u = Next()*Segments;
            int i = Mathf.Min((int)u, Segments-1);
            Stream a = rays[i], b = rays[i+1];
            if (a.onCar != b.onCar || (a.end-b.end).sqrMagnitude > .0256f)
                return u-i < .5f ? a : b;
            a.start = Vector3.Lerp(a.start,b.start,u-i);
            a.end = Vector3.Lerp(a.end,b.end,u-i);
            return a;
        }

        void Flight(ParticleSystem ps, Stream ray, float speed, float size, Color color)
        {
            Vector3 delta = ray.end-ray.start;
            float distance = delta.magnitude;
            if (distance < .045f) return;
            // Stratify births along the active jet to avoid a train of discrete
            // pulses at low frame rates. Every particle dies by its own impact.
            float f = Next()*.73f;
            Emit(ps,ray.start+delta*f,delta*(speed/distance)+Vector3.right*travelSpeed,size,
                 distance*(1-f)/speed,color);
        }

        void Drip(float x, int side)
        {
            float y = Range(.41f,.79f);
            float width = surface.HalfWidth(x,y);
            if (width < .01f) return;
            Vector3 p = new Vector3(x,y,side*(width+.011f));
            Vector3 v = new Vector3(Range(-.06f,.06f),-.32f,side*Range(.07f,.16f));
            Emit(rig.psCarWaterDrip,p,v,Range(.013f,.024f),Mathf.Sqrt(.204f*y)-.031f,Water);
        }

        void Brush(Transform rotor, int side, float factor, float foam)
        {
            if (!rotor) return;
            Vector3 center = rotor.position;
            bool top = side == 0;
            Vector3 axis = top ? Vector3.back : Vector3.down*side;
            int n = Count(factor*(top ? 488 : 302));
            for (int i=0; i<n; ++i)
            {
                float a = Range(-1.14f,1.14f);
                Vector3 radial = top ? new Vector3(Mathf.Sin(a),-Mathf.Cos(a),0)
                                     : new Vector3(Mathf.Sin(a),0,-side*Mathf.Cos(a));
                Vector3 p = center+(top ? Vector3.forward*Range(-.947f,.947f)
                                        : Vector3.up*Range(-.985f,.47f));
                float radius = top ? .285f : Mathf.Abs(p.y-1)<.13f ? .17f : .195f;
                p += radial*radius;
                if (hasCar)
                {
                    // Compressed brush tips can sit inside the undeformed silhouette.
                    if (top)
                    {
                        float roof=surface.Height(p.x,p.z);
                        if (roof<.04f || p.y-roof>.077f) continue;
                        p.y = Mathf.Max(p.y,roof+.009f);
                    }
                    else
                    {
                        float flank=surface.HalfWidth(p.x,p.y);
                        if (flank<.04f || side*p.z-flank>.072f) continue;
                        p.z = side*Mathf.Max(side*p.z,flank+.01f);
                    }
                }
                Vector3 v = Vector3.Cross(axis,radial)*(radius*(top ? 7.435f : 5.969f)*Range(.77f,1.26f))
                          + radial*Range(.11f,.46f)+axis*Range(-.73f,.73f);
                if (!top) v.z += side*.37f;
                Emit(rig.psBrushDroplets,p,v,Range(.013f,.029f),Range(.14f,.36f),Color.Lerp(Water,Suds,foam));
                if (Next()<.29f)
                    Emit(rig.psBrushMist,p,v*.43f,Range(.08f,.22f),Range(.14f,.32f),Mist);
            }
        }

        void Air(float gx, float wet)
        {
            // Parallel streamlines begin inside the 24 mm slot. Each has an
            // independent phase, length and landing point, including at the pillars.
            for (int j=-12; j<=12; ++j)
            {
                float seed = (j+12)*.618034f;
                Vector3 start = new Vector3(gx-.475f,2.455f,j*.086f);
                Stream ray = Trace(start,Knife,(2.455f-.009f)/(-Knife.y),0);
                if(!ray.onCar) ray.end=start+Knife*(.49f+.13f*Mathf.Sin(3f*clock+seed));
                float d = (ray.end-start).magnitude;
                Vector3 span = new Vector3(.335f,-.1354f,1f+.12f*Mathf.Sin(5.7f*seed));
                Vector2 layer = new Vector2(2,seed);
                for (int sign=-1; sign<=1; sign+=2)
                {
                    Vertex(start+span*(.026f*sign),sign,.026f,0,0,layer);
                    Vertex(ray.end+span*(.073f*sign),sign,.073f,d,1,layer);
                }
                Quad();
                int n = Count(ray.onCar ? 12 : 4);
                for (int k=0; k<n; ++k)
                    Flight(rig.psAirKnife,ray,Range(11,15),Range(.017f,.036f),new Color(.77f,.93f,1,.22f));
                if (!ray.onCar) continue;
                if((j&1)==0) Wake(ray.end,seed,j,wet);
                // Blown-off water follows the roof, then shears outwards across the shoulders.
                int plume = Count(9f+wet*18f);
                for(int k=0;k<plume;k++)
                {
                    Vector3 peel = new Vector3(Range(-3.9f,-2.35f),Range(.40f,1.48f),
                        Mathf.Sign(start.z)*Range(.25f,1.24f));
                    Emit(rig.psWaterAtomizedMist,ray.end+Vector3.up*.033f,peel,
                        Range(.12f,.229f),Range(.13f,.30f),new Color(.79f,.915f,.99f,.15f+.18f*wet));
                }
                n = Count(6.3f+wet*37);
                for (int k=0; k<n; ++k)
                {
                    Vector3 v = new Vector3(Range(-4.6f,-1.8f),Range(.35f,1.38f),
                                            Mathf.Sign(start.z)*Range(.23f,1.69f));
                    Emit(rig.psAirBlowOffMist,ray.end+Vector3.up*.012f,v,
                         Range(.011f,.027f),Range(.10f,.26f),Water);
                }
            }
        }

        // Fine atomised water shears along the local skin before lifting off.
        // Each wake has only six spans, and no geometry survives a power cut.
        void Wake(Vector3 p,float seed,int jet,float wet)
        {
            float phase=seed*13.72f;
            float outer=jet/12f;
            float length=.88f+.27f*wet+.21f*Mathf.Cos(phase+clock*4.1f);
            float drift=(.62f+.12f*Mathf.Sin(phase+clock*3.2f))*outer;
            float lastHeight=p.y;
            var layer = new Vector2(3f+wet,seed);
            for(int q=0;q<=6;q++)
            {
                float a=q/6f;
                float bend=Mathf.Sin(phase+clock*9-6*a);
                float x=p.x-a*length;
                float z=p.z+drift*a+.047f*a*bend;
                float roof=surface.Height(x,z);
                float h=Mathf.Max(roof,lastHeight-.068f);
                lastHeight=h;
                float lift=.018f+a*(.084f+.15f*a+.058f*bend);
                float width=.026f+.14f*a;
                Vector3 mid=new Vector3(x,h+lift,z);
                Vector3 spread=new Vector3(.07f,.46f+.25f*Mathf.Cos(phase),.79f);
                Vertex(mid-spread*width,-1,width,a*length,a,layer);
                Vertex(mid+spread*width,1,width,a*length,a,layer);
                if(q>0)Quad();
            }
        }

        // Local deterministic sampling leaves the simulated plant's RNG untouched.
        float Next()
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (state >> 8)*(1f/16777216f);
        }
        float Range(float min,float max) => min+(max-min)*Next();
        int Count(float perSecond) => (int)(dt*perSecond+Next());

        void Emit(ParticleSystem ps, Vector3 p, Vector3 v, float size, float life, Color color)
        {
            if (!ps || life <= 0) return;
            if (!ps.isPlaying) ps.Play(false);
            var burst = new ParticleSystem.EmitParams {
                applyShapeToPosition = false,
                position = p, velocity = v, startSize = size,
                startLifetime = life, startColor = color
            };
            ps.Emit(burst,1);
        }
    }
}
