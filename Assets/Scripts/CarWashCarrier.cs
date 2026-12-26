using System.Collections.Generic;
using UnityEngine;

namespace CarWashTwin
{
    // One world-space mesh for the moving parts omitted from the FBX. The guide,
    // fixed saddle and travelling manifold already belong to the imported model.
    internal sealed class CarWashCarrier : System.IDisposable
    {
        private const int Links = 64, Sections = Links * 4, Sides = 8;
        private const float FixedX = -.869f, RailZ = -1.953f, Height = .065f;
        private const float Radius = .115f, Runs = 3.928f, Arc = Mathf.PI * Radius;
        private const float Length = Runs + Arc, Pitch = Length / Links;

        private enum Finish { Black, Alloy, Pivot, Pin, Clip, Water, Detergent, Power }
        private static readonly string[] Names = {
            "SafetyBlackInd", "GantryAnodizedPro", "Rubber", "ChromeSatinPro",
            "SafetyYellowInd", "PipeWaterBlue", "PipeDetGreen", "PressureHoseBlk"
        };

        private readonly GameObject node;
        private readonly Mesh mesh;
        private readonly Geometry geometry;
        private float lastX = float.NaN;

        internal CarWashCarrier(CarWashVisualRig rig)
        {
            if (!rig.gantryRoot) return;
            Transform frame = rig.gantryRoot.Find("Gantry_Frame");
            Renderer renderer = frame ? frame.GetComponent<Renderer>() : null;
            var materials = new Material[Names.Length];
            if (renderer)
            {
                foreach (Material material in renderer.sharedMaterials)
                {
                    if (!material) continue;
                    int i = System.Array.IndexOf(Names, material.name.Replace(" (Instance)", ""));
                    if (i >= 0) materials[i] = material;
                }
            }
            for (int i = 0; i < Names.Length; ++i)
            {
                if (materials[i]) continue;
                Debug.LogError("Gantry_Frame missing carrier material " + Names[i], rig);
                return;
            }

            var indices = new List<int>[materials.Length];
            for (int i = 0; i < indices.Length; ++i) indices[i] = new List<int>();
            geometry = new Geometry(indices);
            mesh = new Mesh { name = "Service carrier / 64 links" };
            mesh.MarkDynamic();
            SetPosition(rig.gantryRoot.position.x);
            mesh.subMeshCount = materials.Length;
            for (int i = 0; i < indices.Length; ++i) mesh.SetTriangles(indices[i], i, i == indices.Length - 1);

            node = new GameObject("Gantry_ServiceCarrier") { layer = frame.gameObject.layer };
            node.transform.SetParent(rig.transform, true);
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            node.AddComponent<MeshRenderer>().sharedMaterials = materials;
        }

        internal void SetPosition(float worldGantryX)
        {
            if (worldGantryX == lastX || !mesh) return;
            lastX = worldGantryX;
            geometry.Pose(worldGantryX);
            const UnityEngine.Rendering.MeshUpdateFlags flags = UnityEngine.Rendering.MeshUpdateFlags.DontRecalculateBounds;
            mesh.SetVertices(geometry.positions, 0, geometry.positions.Length, flags);
            mesh.SetNormals(geometry.normals, 0, geometry.normals.Length, flags);

            // Enclose the bend and both couplings, including protruding pins.
            float left = (FixedX + worldGantryX - Runs) * .5f - Radius - .052f;
            float right = Mathf.Max(FixedX, worldGantryX) + .052f;
            mesh.bounds = new Bounds(new Vector3((left + right) * .5f, Height + Radius, RailZ),
                new Vector3(right - left, .34f, .18f));
        }

        public void Dispose()
        {
            if (node) Object.Destroy(node);
            if (mesh) Object.Destroy(mesh);
        }

        // Local axes are tangent, inward normal, and width (-world Z), respectively.
        // Each plate assembly is rigid. The three flexible lines share a denser
        // sequence of stations so their cross sections stay normal to the bend.
        private sealed class Geometry
        {
            internal readonly Vector3[] positions, normals;
            private readonly Vector3[] rest, directions;
            private readonly int[] end = new int[Links + Sections + 1];

            internal void Pose(float gx)
            {
                // Lower and upper straight lengths sum to Runs. Both meet at
                // the same X, so the elbow travels at half the gantry speed.
                float bend = (FixedX + gx - Runs) * .5f;
                float lower = FixedX - bend;
                int j = 0;
                for (int i = 0; i < end.Length; ++i)
                {
                    float s = i < Links ? (i + .5f) * Pitch : (i - Links) * (Length / Sections);
                    float x, y, c, h;
                    if (s <= lower)
                    {
                        x = FixedX - s; y = Height; c = 1; h = 0;
                    }
                    else if (s >= lower + Arc)
                    {
                        x = gx - (Length - s); y = Height + 2 * Radius; c = -1; h = 0;
                    }
                    else
                    {
                        float t = (s - lower) / Radius;
                        c = Mathf.Cos(t); h = Mathf.Sin(t);
                        x = bend - Radius * h; y = Height + Radius * (1 - c);
                    }
                    for (; j < end[i]; ++j)
                    {
                        Vector3 p = rest[j], n = directions[j];
                        positions[j] = new Vector3(x - c*p.x + h*p.y, y + h*p.x + c*p.y, RailZ - p.z);
                        normals[j] = new Vector3(-c*n.x + h*n.y, h*n.x + c*n.y, -n.z);
                    }
                }
            }

            internal Geometry(List<int>[] indices)
            {
                var points = new List<Vector3>(24000);
                var axes = new List<Vector3>(24000);
                for (int i = 0; i < Links; ++i)
                {
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        float w = sign * .068f;
                        Box(i % 2 == 0 ? Finish.Black : Finish.Alloy, new Vector3(0, 0, w),
                            new Vector3(Pitch * .974f, .060f, .017f), .006f);
                        Cylinder(Finish.Pivot, w, .019f, .011f, 12, .001f);
                        Cylinder(Finish.Pin, w + sign * .012f, .009f, .003f, 10, 0);
                    }
                    Box(Finish.Alloy, new Vector3(0, .023f, 0), new Vector3(.022f, .011f, .137f), .002f);
                    Box(Finish.Black, new Vector3(0, -.023f, 0), new Vector3(.019f, .010f, .131f), .002f);
                    if (i % 6 == 0)
                        Box(Finish.Clip, new Vector3(0, .030f, 0), new Vector3(.014f, .004f, .047f), .001f);
                    end[i] = points.Count;
                }
                for (int i = 0; i <= Sections; ++i)
                {
                    Ring(Finish.Water, -.033f, .014f, i);
                    Ring(Finish.Detergent, .033f, .010f, i);
                    Ring(Finish.Power, 0, .009f, i);
                    end[Links + i] = points.Count;
                }
                rest = points.ToArray();
                directions = axes.ToArray();
                positions = new Vector3[rest.Length];
                normals = new Vector3[rest.Length];

                void Vertex(Vector3 p, Vector3 n)
                {
                    points.Add(p);
                    axes.Add(n);
                }

                void Triangle(Finish f, int a, int b, int c)
                {
                    List<int> dst = indices[(int)f];
                    dst.Add(a); dst.Add(b); dst.Add(c);
                }

                void Quad(Finish f, int a, int b, int c, int d)
                {
                    Triangle(f, a, b, c);
                    Triangle(f, a, c, d);
                }

                // Three vertices per corner give flat faces with rounded bevels.
                void Box(Finish f, Vector3 center, Vector3 size, float bevel)
                {
                    int start = points.Count;
                    Vector3 inside = size * .5f - Vector3.one * bevel;
                    for (int k = 0; k < 8; ++k)
                    {
                        Vector3 sign = new Vector3((k & 1) == 0 ? -1 : 1,
                            (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1);
                        Vector3 p = center + Vector3.Scale(inside, sign);
                        int a = points.Count;
                        for (int axis = 0; axis < 3; ++axis)
                        {
                            Vector3 n = Vector3.zero;
                            n[axis] = sign[axis];
                            Vertex(p + n * bevel, n);
                        }
                        if (sign.x * sign.y * sign.z > 0) Triangle(f, a, a+1, a+2);
                        else Triangle(f, a, a+2, a+1);
                    }
                    for (int axis = 0; axis < 3; ++axis)
                    {
                        int u = (axis+1)%3, v = (axis+2)%3;
                        int bit = 1 << axis, du = 3 << u, dv = 3 << v;
                        int lo = start + axis, hi = lo + bit*3;
                        Quad(f, lo, lo+dv, lo+du+dv, lo+du);
                        Quad(f, hi, hi+du, hi+du+dv, hi+dv);
                        for (int k = 0; k < 8; ++k)
                        {
                            if ((k & bit) != 0) continue;
                            int a = start + k*3 + u, b = start + k*3 + v;
                            if (((k >> u) & 1) != ((k >> v) & 1)) (a, b) = (b, a);
                            Quad(f, a, b, b+bit*3, a+bit*3);
                        }
                    }
                }

                void Cylinder(Finish f, float w, float r, float half, int sides, float bevel)
                {
                    int start = points.Count;
                    Vector3 p = new Vector3(.028f, 0, w);
                    for (int k = 0; k < sides; ++k)
                    {
                        float t = 2 * Mathf.PI * k / sides;
                        Vector3 n = new Vector3(Mathf.Cos(t), Mathf.Sin(t), 0);
                        Vector3 dz = Vector3.forward * (half - bevel);
                        Vertex(p + n*r - dz, n);
                        Vertex(p + n*r + dz, n);
                        Vertex(p + n*(r-bevel) - Vector3.forward*half, Vector3.back);
                        Vertex(p + n*(r-bevel) + Vector3.forward*half, Vector3.forward);
                        int a = start + k*4, b = start + (k+1)%sides*4;
                        Quad(f, a, b, b+1, a+1);
                        if (bevel > 0)
                        {
                            Quad(f, a+2, b+2, b, a);
                            Quad(f, a+1, b+1, b+3, a+3);
                        }
                        if (k > 0 && k < sides-1)
                        {
                            Triangle(f, start+2, b+2, a+2);
                            Triangle(f, start+3, a+3, b+3);
                        }
                    }
                }

                void Ring(Finish f, float w, float r, int section)
                {
                    int start = points.Count;
                    for (int k = 0; k < Sides; ++k)
                    {
                        float t = 2 * Mathf.PI * k / Sides;
                        Vector3 n = new Vector3(0, Mathf.Cos(t), Mathf.Sin(t));
                        Vertex(new Vector3(0, 0, w) + n*r, n);
                        if (section == 0) continue;
                        int a = start + k, b = start + (k+1)%Sides;
                        Quad(f, a - 3*Sides, b - 3*Sides, b, a);
                    }
                }
            }
        }
    }
}
