using UnityEngine;

namespace CarWashTwin
{
    /// <summary>
    /// Animates the articulated 1:1 industrial car wash 3D rig, contour-tracking brushes,
    /// multi-layered realistic water-jet/droplet/aerosol-mist/snow-foam/air-knife VFX,
    /// dynamic surface-height splash tracking, wet car paint sheen, live beacons + point lights,
    /// and smooth car entry/exit driven by CarWashPLCSimulator.
    /// </summary>
    [DefaultExecutionOrder(40)]
    public class CarWashVisualRig : MonoBehaviour
    {
        [Header("PLC Source")]
        public CarWashPLCSimulator plc;

        [Header("Articulated Rig References")]
        public Transform gantryRoot;
        public Transform topBrushCarriage;
        public Transform topBrushRotor;
        public Transform sideBrushFront;
        public Transform sideBrushRear;
        public Transform blowerImpeller0;
        public Transform blowerImpeller1;
        public Transform blowerImpeller2;
        public Transform carRoot;
        public Transform[] carWheels;

        [Header("Subtle Translucent Spray Sheet Backing")]
        public Renderer waterCurtainRenderer;
        public Renderer foamCurtainRenderer;
        public Renderer airCurtainRenderer;

        [Header("Multi-Layered Fluid, Droplet & Mist Particle Systems")]
        public ParticleSystem psWaterTop;
        public ParticleSystem psWaterSideFront;
        public ParticleSystem psWaterSideRear;
        public ParticleSystem psWaterAtomizedMist;
        public ParticleSystem psWaterSplash;
        public ParticleSystem psCarWaterDrip;
        public ParticleSystem psFoamSpray;
        public ParticleSystem psFoamAerosol;
        public ParticleSystem psCarFoamCling;
        public ParticleSystem psBrushMist;
        public ParticleSystem psBrushDroplets;
        public ParticleSystem psAirKnife;
        public ParticleSystem psAirBlowOffMist;

        [Header("Live Beacons, Practical Lights & HMI")]
        public Renderer towerRed;
        public Renderer towerAmber;
        public Renderer towerGreen;
        public Renderer sq1LampDome;
        public Renderer sq2LampDome;
        public Renderer entryLightGreen;
        public Renderer entryLightRed;
        public Renderer b1LaserBeam;
        public Renderer hmiScreenRenderer;
        public Texture2D hmiIdleTex;
        public Texture2D hmiRunningTex;

        public Light gantryArchLight;
        public Light towerStatusLight;
        public Light sq1GlowLight;
        public Light sq2GlowLight;

        [Header("Car Surface Wetness")]
        public Renderer carBodyRenderer;

        [Header("Travel Bounds (Unity World X: +X = SQ1 Left Home, -X = SQ2 Right Limit)")]
        public float gantryHomeX = 2.55f;
        public float gantryRightLimitX = -3.45f;
        public float carParkedX = -1.03f;
        public float carExitOffsetX = -6.8f;

        CarWashSurface surface;
        CarWashMechanism mechanism;
        CarWashCarrier carrier;
        CarWashMedia media;
        CarWashContact contact;
        float _blowerRpmFactor, _carSlideT;
        bool _lastHmiRunning;
        Material _mTowerR, _mTowerA, _mTowerG, _mSq1, _mSq2, _mEntryG, _mEntryR, _mBeam, _mHmi;
        void Start()
        {
            // Keep one reflection capture per load. On laptops avoid the highest
            // quality preset's long shadow frustum and extra full-screen passes.
            QualitySettings.pixelLightCount=2;
            QualitySettings.shadowDistance=20f;
            QualitySettings.shadowCascades=2;
            QualitySettings.shadows=ShadowQuality.All;
            QualitySettings.realtimeReflectionProbes=true;
            QualitySettings.vSyncCount=0;
            Application.targetFrameRate=60;
            _mTowerR=towerRed.material;_mTowerA=towerAmber.material;_mTowerG=towerGreen.material;
            _mSq1=sq1LampDome.material;_mSq2=sq2LampDome.material;
            _mEntryG=entryLightGreen.material;_mEntryR=entryLightRed.material;_mBeam=b1LaserBeam.material;
            _mHmi=hmiScreenRenderer.material;
            _lastHmiRunning=true;
            surface=new CarWashSurface(this);
            mechanism=new CarWashMechanism(this);
            carrier=new CarWashCarrier(this);
            media=new CarWashMedia(this,surface);
            contact=new CarWashContact(this);
            ApplyVisuals(plc.Snapshot,0f);
        }
        void OnDestroy()
        {
            media?.Dispose();
            carrier?.Dispose();
            mechanism?.Dispose();
            surface?.Dispose();
            contact?.Dispose();
            foreach(var m in new[]{_mTowerR,_mTowerA,_mTowerG,_mSq1,_mSq2,_mEntryG,_mEntryR,_mBeam,_mHmi})
                if(m)Destroy(m);
        }

        void Update()
        {
            if(media!=null)ApplyVisuals(plc.Snapshot,Mathf.Min(Time.deltaTime,.05f));
        }

        public Vector3 GetGantryWorldCenter()
        {
            return new Vector3(gantryRoot.position.x,1.55f,gantryRoot.position.z);
        }
        void ApplyVisuals(CarWashSnapshot s,float dt)
        {
            float simDt=dt*s.TimeScale;
            float gx=Mathf.Lerp(gantryHomeX,gantryRightLimitX,s.GantryNorm);
            Vector3 center=gantryRoot.position;
            center.x=gx;gantryRoot.position=center;
            carrier.SetPosition(gx);
            _carSlideT=Mathf.MoveTowards(_carSlideT,s.DI_CarPresent?0f:1f,dt*.63f);
            var cp=carRoot.position;
            float x=carParkedX+carExitOffsetX*Mathf.SmoothStep(0,1,_carSlideT);
            float roll=(x-cp.x)*Mathf.Rad2Deg/.342f;
            cp.x=x;carRoot.position=cp;
            if(Mathf.Abs(roll)>1e-5f)
                foreach(var wheel in carWheels)wheel.Rotate(0,roll,0,Space.Self);
            surface.SetCarX(x);
            mechanism.Apply(s,simDt);
            surface.Apply(s,gx,simDt);
            media.Apply(s,dt);

            _blowerRpmFactor=(!s.Safety_OK||s.Fault_Latch)?0:Mathf.MoveTowards(_blowerRpmFactor,s.DO_BlowerRun?1f:0f,simDt*2.2f);
            if(_blowerRpmFactor>.001f)
            {
                float deg=1030f*_blowerRpmFactor*simDt;
                blowerImpeller0.Rotate(0,0,deg,Space.Self);
                blowerImpeller1.Rotate(0,0,-deg,Space.Self);
                blowerImpeller2.Rotate(0,0,deg,Space.Self);
            }
            // Industrial Signal Tower, Limit Beacons, Dynamic Practical Halos & TP700 Screen
            bool strobe = Mathf.Sin(Time.unscaledTime * 11f) > 0f;
            SetEmissive(_mTowerR, new Color(1.0f, 0.10f, 0.08f), s.DO_AlarmLamp ? (strobe ? 3.2f : 0.35f) : 0.02f);
            SetEmissive(_mTowerA, new Color(1.0f, 0.65f, 0.06f), s.Homing_Active ? (strobe ? 2.6f : 0.4f) : (s.DO_HomeLamp ? 1.5f : 0.05f));
            SetEmissive(_mTowerG, new Color(0.08f, 0.95f, 0.42f), s.DO_StartLamp ? 2.6f : 0.02f);

            SetEmissive(_mSq1, new Color(0.08f, 0.95f, 0.45f), s.DI_LimitL ? 2.8f : 0.08f);
            SetEmissive(_mSq2, new Color(1.0f, 0.62f, 0.08f), s.DI_LimitR ? 2.8f : 0.08f);

            bool bayBusy = s.Auto_Run || s.Homing_Active || s.Fault_Latch || s.DI_CarPresent;
            SetEmissive(_mEntryR, new Color(1.0f, 0.14f, 0.10f), bayBusy ? 2.5f : 0.04f);
            SetEmissive(_mEntryG, new Color(0.08f, 0.92f, 0.38f), !bayBusy ? 2.6f : 0.04f);

            if (b1LaserBeam != null)
            {
                // B1 is interrupted by the parked rear quarter. No beam through the car.
                b1LaserBeam.enabled=surface.HalfWidth(-2.94f,.58f)<.03f;
                if(b1LaserBeam.enabled)SetEmissive(_mBeam,new Color(.94f,.08f,.07f),1.2f);
            }

            // Dynamic practical lights inside gantry arch & on signal tower / limit switches
            if (gantryArchLight != null)
            {
                float targetArchInt = s.DO_DetSpray ? .42f : (s.DO_WaterPump || s.DO_BrushRun || s.DO_BlowerRun) ? .60f : .32f;
                gantryArchLight.intensity = Mathf.Lerp(gantryArchLight.intensity, targetArchInt, 1f - Mathf.Exp(-6f * dt));
                gantryArchLight.color = s.DO_DetSpray
                    ? new Color(0.95f, 0.99f, 1.0f)
                    : (s.DO_BlowerRun ? new Color(0.84f, 0.96f, 1.0f) : new Color(0.92f, 0.97f, 1.0f));
            }
            if (towerStatusLight != null)
            {
                if (s.DO_AlarmLamp)
                {
                    towerStatusLight.color = new Color(1.0f, 0.15f, 0.10f);
                    towerStatusLight.intensity = strobe ? 0.95f : 0.15f;
                }
                else if (s.Homing_Active)
                {
                    towerStatusLight.color = new Color(1.0f, 0.68f, 0.12f);
                    towerStatusLight.intensity = strobe ? 0.75f : 0.20f;
                }
                else if (s.DO_StartLamp)
                {
                    towerStatusLight.color = new Color(0.15f, 0.95f, 0.45f);
                    towerStatusLight.intensity = 0.65f;
                }
                else
                {
                    towerStatusLight.color = new Color(1.0f, 0.72f, 0.20f);
                    towerStatusLight.intensity = s.DO_HomeLamp ? 0.40f : 0.12f;
                }
            }
            if (sq1GlowLight != null) sq1GlowLight.intensity = s.DI_LimitL ? 0.55f : 0.0f;
            if (sq2GlowLight != null) sq2GlowLight.intensity = s.DI_LimitR ? 0.55f : 0.0f;

            if (_mHmi != null)
            {
                bool runningNow = s.Auto_Run || s.Homing_Active;
                if (runningNow != _lastHmiRunning || _mHmi.mainTexture == null)
                {
                    _lastHmiRunning = runningNow;
                    Texture2D tex = runningNow ? hmiRunningTex : hmiIdleTex;
                    if (tex != null)
                    {
                        _mHmi.mainTexture = tex;
                        _mHmi.SetTexture("_EmissionMap", tex);
                        _mHmi.EnableKeyword("_EMISSION");
                        _mHmi.SetColor("_EmissionColor", Color.white * .94f);
                    }
                }
            }
        }

        private void SetEmissive(Material m, Color col, float intensity)
        {
            if (m == null) return;
            m.EnableKeyword("_EMISSION");
            // A strong diffuse lens made the unpowered green entry signal appear lit.
            if (m!=_mBeam)
            {
                bool lit = intensity > .10f;
                Color lens=col*(lit?.55f:.27f);
                lens.a=1f;
                m.color=lens;
                if(!lit) intensity=.0f;
            }
            m.SetColor("_EmissionColor", col * intensity);
        }

    }
}
