using UnityEngine;
using UnityEngine.Rendering;
using System;
using System.Collections.Generic;
using Object=UnityEngine.Object;
namespace CarWashTwin
{
    // Broad, low-frequency contact occlusion between the rails, tyres and floor.
    // Three shared-material batches. They are rigid children of their assemblies.
    internal sealed class CarWashContact : IDisposable
    {
        readonly List<Mesh> geometry=new List<Mesh>();
        readonly List<GameObject> nodes=new List<GameObject>();
        readonly Material material;
        public CarWashContact(CarWashVisualRig r)
        {
            material=new Material(Resources.Load<Shader>("WashContact"));
            var car=r.carRoot;
            var station=r.gantryRoot;
            var patches=new List<(float,float,float,float,float)>();
            void patch(float x,float z,float w,float d,float strength)=>patches.Add((x,z,w,d,strength));
            patch(car.position.x,0,2.77f,1.27f,.64f);
            patch(car.position.x,0,2.50f,1.05f,.61f);
            foreach(var wheel in r.carWheels)
            {
                var p=wheel.position;
                patch(p.x,p.z,.51f,.34f,.52f);
                patch(p.x,p.z,.24f,.19f,.87f);
            }
            Batch("Tyres",car,patches);patches.Clear();
            foreach(float z in new[]{-1.52f,1.52f})
            {
                patch(station.position.x,z,1.32f,.57f,.46f);
                patch(station.position.x,z,.92f,.32f,.57f);
            }
            Batch("Bogie",station,patches);patches.Clear();
            patch(4.62f,-.91f,.93f,.65f,.72f);patch(3.65f,-2.55f,.84f,.49f,.77f);
            patch(.35f,-2.52f,1.32f,.76f,.51f);
            foreach(float z in new[]{-1.52f,1.52f})patch(-.45f,z,6.6f,.28f,.44f);
            Batch("Plant",r.transform,patches);
        }
        void Batch(string name,Transform parent,List<(float,float,float,float,float)> spots)
        {
            var node=new GameObject("Contact "+name);
            node.transform.SetParent(parent,true);
            var v=new List<Vector3>();var uv=new List<Vector3>();var f=new List<int>();
            foreach(var (x,z,w,h,a) in spots)
            {
                int i=v.Count;
                foreach(int j in new[]{0,1,3,2})
                {
                    float u=2*(j&1)-1,b=2*(j>>1)-1;
                    v.Add(new Vector3(x+u*w,.0025f,z+b*h));uv.Add(new Vector3(u,b,a));
                }
                f.AddRange(new[]{i,i+2,i+1,i,i+3,i+2});
            }
            var mesh=new Mesh{name=node.name};
            mesh.SetVertices(v);mesh.SetUVs(0,uv);mesh.SetTriangles(f,0);mesh.UploadMeshData(true);
            node.AddComponent<MeshFilter>().sharedMesh=mesh;
            var renderer=node.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=material;renderer.shadowCastingMode=ShadowCastingMode.Off;
            renderer.receiveShadows=false;renderer.lightProbeUsage=LightProbeUsage.Off;
            nodes.Add(node);geometry.Add(mesh);
        }
        public void Dispose()
        {
            foreach(var mesh in geometry)Object.Destroy(mesh);
            foreach(var o in nodes)Object.Destroy(o);
            Object.Destroy(material);
        }
    }
}
