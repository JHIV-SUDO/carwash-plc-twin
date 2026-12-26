using System;
using UnityEngine;

namespace CarWashTwin
{
    /// <summary>Tracks linear slides in metres. The PLC alone commands the three rotors.</summary>
    internal sealed class CarWashMechanism : IDisposable
    {
        const float LiftHome = 1.980f, SideHome = 1.135f;
        const int Stations = 601;
        readonly float[] stroke = new float[Stations * 2];
        readonly CarWashVisualRig rig;
        readonly Transform frontSupport, rearSupport;
        readonly Transform[] wheels = new Transform[4];
        readonly Quaternion[] wheelRest = new Quaternion[4];
        readonly Renderer[] drums = new Renderer[3];
        readonly Material[][] original = new Material[3][];
        readonly Material[][] clothed = new Material[3][];
        float lift = LiftHome, reach = SideHome;
        bool disposed;

        internal CarWashMechanism(CarWashVisualRig rig)
        {
            this.rig = rig;
            // Increasing Blender X from -2.55 to 3.45 by 10 mm. Float32 pairs
            // already include the +300 mm top and -330 mm side axle offsets.
            var file = Resources.Load<TextAsset>("BrushStroke");
            byte[] bytes = file ? file.bytes : null;
            if (bytes == null || bytes.Length != stroke.Length * sizeof(float))
                throw new InvalidOperationException("Expected 601 height/reach pairs in Resources/BrushStroke.bytes");
            Buffer.BlockCopy(bytes, 0, stroke, 0, bytes.Length);

            frontSupport = rig.gantryRoot.Find("SideSupport_F");
            rearSupport = rig.gantryRoot.Find("SideSupport_R");
            string[] names = { "TravelWheel_FL", "TravelWheel_FR", "TravelWheel_RL", "TravelWheel_RR" };
            for (int i = 0; i < wheels.Length; ++i)
            {
                wheels[i] = rig.gantryRoot.Find(names[i]);
                wheelRest[i] = wheels[i].rotation;
            }

            var shader = Resources.Load<Shader>("WashCloth");
            if (!shader || !shader.isSupported)
                throw new InvalidOperationException("Resources/WashCloth shader missing or unsupported");
            Bind(0, rig.topBrushRotor, shader);
            Bind(1, rig.sideBrushFront, shader);
            Bind(2, rig.sideBrushRear, shader);
        }

        void Bind(int drum, Transform rotor, Shader shader)
        {
            var renderer = drums[drum] = rotor.GetComponent<Renderer>();
            var source = original[drum] = renderer.sharedMaterials;
            var target = clothed[drum] = (Material[])source.Clone();
            for (int i = 0; i < source.Length; ++i)
            {
                Material m = source[i];
                if (!m) continue;
                string name = m.name;
                if (!name.Contains("BrushNavy") && !name.Contains("BrushTeal") && !name.Contains("BrushGray"))
                    continue; // Bearings, shaft and retaining rings stay rigid.
                var strip = new Material(shader) { name = name + " (flex)", color = m.color };
                strip.SetFloat("_Glossiness", m.HasProperty("_Glossiness") ? m.GetFloat("_Glossiness") : 0.39f);
                strip.SetFloat("_Side", drum == 0 ? 0f : 1f);
                target[i] = strip;
            }
            renderer.sharedMaterials = target;
        }

        internal void Apply(CarWashSnapshot s, float simDt)
        {
            if (disposed || !s.Safety_OK || s.Fault_Latch) return;
            Vector3 root = rig.gantryRoot.position;
            // Absolute no-slip phase. Returning to SQ1 exactly undoes the outbound rotation.
            Quaternion roll = Quaternion.AngleAxis((2.55f - root.x) * (Mathf.Rad2Deg / 0.105f), Vector3.forward);
            for (int i = 0; i < wheels.Length; ++i)
                wheels[i].rotation = roll * wheelRest[i];

            // The measured profile is car-relative, including while entering or leaving.
            float gx = rig.carRoot.position.x - root.x + 1.03f;
            float u = Mathf.Clamp((gx + 2.55f) * 100f, 0f, Stations - 1);
            int index = Mathf.Min((int)u, Stations - 2);
            float fraction = u - index;
            int j = index * 2;
            float top = Mathf.Lerp(stroke[j], stroke[j + 2], fraction);
            float side = Mathf.Lerp(stroke[j + 1], stroke[j + 3], fraction);

            bool stepping = s.Auto_Run && (s.Step == WashStep.S5_ScrubRightMove || s.Step == WashStep.S6_ScrubRightDwell ||
                                           s.Step == WashStep.S7_ScrubLeftMove || s.Step == WashStep.S8_ScrubLeftDwell);
            bool running = s.DO_BrushRun && !s.Homing_Active;
            float dt = Mathf.Max(0f, simDt);
            if (s.DI_CarPresent && (running || stepping) && !s.Homing_Active)
            {
                // Direct geometric tracking avoids servo lag at the mirror and the windscreen.
                lift = top;
                reach = side;
            }
            else
            {
                // Release against the same lower bounds if a wash is interrupted over the car.
                lift = Mathf.Max(top, Mathf.MoveTowards(lift, LiftHome, 1.25f * dt));
                reach = Mathf.Max(side, Mathf.MoveTowards(reach, SideHome, 0.18f * dt));
            }
            Vector3 carriage = rig.topBrushCarriage.position;
            carriage.y = root.y + lift;
            rig.topBrushCarriage.position = carriage;
            TranslateSide(rig.sideBrushFront, frontSupport, root.z + reach);
            TranslateSide(rig.sideBrushRear, rearSupport, root.z - reach);

            // No phase drift during the three-second advance, fault or return home.
            if (!running || dt == 0f) return;
            rig.topBrushRotor.Rotate(Vector3.forward, -426f * dt, Space.World);
            rig.sideBrushFront.Rotate(Vector3.up, -342f * dt, Space.World);
            rig.sideBrushRear.Rotate(Vector3.up, 342f * dt, Space.World);
        }

        static void TranslateSide(Transform rotor, Transform support, float z)
        {
            // Each motor and its moving platen share the rotor's pivot, but never its spin.
            Vector3 p = rotor.position;
            p.z = z;
            rotor.position = p;
            support.position = p;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            for (int d = 0; d < drums.Length; ++d)
            {
                if (drums[d]) drums[d].sharedMaterials = original[d];
                for (int i = 0; i < clothed[d].Length; ++i)
                    if (clothed[d][i] != original[d][i]) UnityEngine.Object.Destroy(clothed[d][i]);
            }
        }
    }
}
